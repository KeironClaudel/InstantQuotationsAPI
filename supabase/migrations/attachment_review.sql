-- Run as project owner. This schema is private to the API, scheduler and worker.
create schema attachment_ops;
revoke all on schema attachment_ops from public;
alter default privileges in schema attachment_ops revoke execute on functions from public;

create table attachment_ops.cases (
    id uuid primary key default gen_random_uuid(),
    object_id uuid not null,
    object_version text not null,
    object_path text not null,
    file_id uuid,
    first_seen timestamptz not null default now(),
    origin text check (origin in ('quotation','admin')),
    reviewer uuid,
    reviewed_at timestamptz,
    kept boolean not null default false,
    attempts int not null default 0,
    last_attempt timestamptz,
    last_result text,
    closed_at timestamptz,
    unique (object_id,object_version)
);
create index cases_path on attachment_ops.cases(object_path) where closed_at is null;
create index if not exists "IX_StoredFiles_RelativePath" on public."StoredFiles" ("RelativePath");
create table attachment_ops.runs (
    id uuid primary key default gen_random_uuid(),
    ticket uuid unique default gen_random_uuid(),
    scheduled_at timestamptz not null default now(),
    started_at timestamptz,
    finished_at timestamptz,
    request_id bigint,
    dry_run boolean not null default false,
    processed int
);

-- Only read the Storage catalog. No direct writes to storage.objects.
create view attachment_ops.inventory with (security_invoker=true) as
select o.id as object_id, o.name as object_path, o.created_at,
       coalesce(o.version, '') || '/' || extract(epoch from o.updated_at)::text as object_version,
       case when (o.metadata->>'size') ~ '^[0-9]{1,15}$' then (o.metadata->>'size')::bigint end as bytes,
       case when valid.shape then split_part(o.name,'/',1)::uuid end as company_id,
       case when valid.shape then split_part(o.name,'/',3)::uuid end as quote_id,
       case when valid.shape then split_part(split_part(o.name,'/',4),'.',1)::uuid end as file_id
from storage.objects o
cross join lateral (select o.name ~ '^([a-f0-9]{32}/){3}[a-f0-9]{32}[.](jpg|png)$' as shape) valid
where o.bucket_id='quotation-attachments';

-- Only a former attachment, in the transaction which unlinks it, can originate an automatic retry.
create function attachment_ops.retire() returns trigger language plpgsql set search_path='' as $$
begin
    insert into attachment_ops.cases(object_id,object_version,object_path,file_id,origin)
    select i.object_id,i.object_version,i.object_path,f."Id",'quotation'
    from public."StoredFiles" f join attachment_ops.inventory i on i.object_path=f."RelativePath"
    where f."Id"=old."StoredFileId" and f."Purpose"='QuotationAttachment'
      and i.file_id=f."Id" and i.company_id=f."CompanyId" and i.quote_id=old."ProformId"
      and i.object_version is not null
    on conflict (object_id,object_version) do update
       set origin='quotation', first_seen=now(), closed_at=null, kept=false, last_result=null
       where attachment_ops.cases.origin is null and attachment_ops.cases.object_path=excluded.object_path;
    return old;
end $$;
create trigger attachment_removed after delete on public."ProformAttachments"
for each row execute function attachment_ops.retire();
create trigger attachment_replaced after update of "StoredFileId" on public."ProformAttachments"
for each row when (old."StoredFileId" is distinct from new."StoredFileId") execute function attachment_ops.retire();

-- Serialise decisions and writes for the same ID. Paths are generated once and never reused.
create function attachment_ops.protect() returns trigger language plpgsql set search_path='' as $$
declare target uuid; target_path text;
begin
    if tg_table_name='StoredFiles' then
        target := new."Id";
        target_path := new."RelativePath";
        if tg_op='UPDATE' and not new."IsActive" and old."RelativePath"=target_path then return new; end if;
    elsif tg_table_name='CompanySettings' then
        target := new."LogoStoredFileId";
    else
        target := new."StoredFileId";
    end if;
    if target is null then return new; end if;
    perform pg_advisory_xact_lock(hashtextextended(target::text,0));
    if exists (select from attachment_ops.cases c where c.origin is not null
               and (c.file_id=target or c.object_path=target_path)) then
        raise exception 'Retired storage object cannot be reused' using errcode='23514';
    end if;
    return new;
end $$;
create trigger protect_attachment before insert or update of "StoredFileId" on public."ProformAttachments"
for each row execute function attachment_ops.protect();
create trigger protect_stored_file before insert or update of "RelativePath","IsActive" on public."StoredFiles"
for each row execute function attachment_ops.protect();
create trigger protect_company_logo before insert or update of "LogoStoredFileId" on public."CompanySettings"
for each row execute function attachment_ops.protect();

-- Material changes, missing proof, any active reference or a nonprivate bucket veto deletion.
create view attachment_ops.review with (security_invoker=true) as
select c.id, c.object_path, i.company_id, company."Name" as company_name, i.quote_id,
       q."Number"::text as quote_number, i.bytes, i.created_at, c.first_seen,
       c.first_seen + interval '7 days' as eligible_at,
       c.attempts, c.last_attempt, c.last_result, c.origin, c.file_id,
       case when safety.ok is not true then 'blocked'
            when c.kept then 'kept'
            when c.origin is not null then 'pending'
            else 'review' end as status
from attachment_ops.cases c
join attachment_ops.inventory i using(object_id,object_version,object_path)
left join public."Companies" company on company."Id"=i.company_id
left join public."Proforms" q on q."Id"=i.quote_id and q."CompanyId"=i.company_id
cross join lateral (
    select i.file_id is not null and i.file_id=c.file_id
       and exists (select from storage.buckets where id='quotation-attachments' and public=false)
       and not exists (select from public."StoredFiles" f where
            (f."RelativePath"=i.object_path or f."Id"=i.file_id)
            and (f."IsActive" or f."Purpose"<>'QuotationAttachment' or f."Id"<>i.file_id
                or f."CompanyId"<>i.company_id or f."RelativePath"<>i.object_path))
       and (c.origin is distinct from 'quotation' or exists (
            select from public."StoredFiles" f where f."Id"=c.file_id and not f."IsActive"
              and f."Purpose"='QuotationAttachment' and f."RelativePath"=c.object_path))
       and not exists (select from public."ProformAttachments" a where a."StoredFileId"=i.file_id)
       and not exists (select from public."CompanySettings" s where s."LogoStoredFileId"=i.file_id)
       as ok
) safety
where c.closed_at is null;

create view attachment_ops.eligible with (security_invoker=true) as
select * from attachment_ops.review where status='pending';
create view attachment_ops.due with (security_invoker=true) as
select * from attachment_ops.eligible where eligible_at<=now()
  and (last_attempt is null or last_attempt < now()-interval '20 hours');

create function attachment_ops.claim_next() returns table(id uuid, object_path text)
language sql set search_path='' as $$
    with pick as (
        select c.id from attachment_ops.cases c join attachment_ops.due d on d.id=c.id
        order by c.last_attempt nulls first, c.first_seen, c.id
        limit 1 for update of c skip locked
    )
    update attachment_ops.cases c set attempts=c.attempts+1, last_attempt=now(), last_result='processing'
    from pick where c.id=pick.id returning c.id,c.object_path
$$;

create function attachment_ops.scan() returns void language plpgsql set search_path='' as $$
begin
    if not exists (select from storage.buckets where id='quotation-attachments' and public=false) then
        raise exception 'Private attachment bucket unavailable';
    end if;
    update attachment_ops.cases c set closed_at=now(), last_result='absent'
    where closed_at is null and not exists (
        select from attachment_ops.inventory i where i.object_id=c.object_id
        and i.object_version=c.object_version and i.object_path=c.object_path);
    insert into attachment_ops.cases(object_id,object_version,object_path,file_id)
    select i.object_id,i.object_version,i.object_path,i.file_id from attachment_ops.inventory i
    where i.created_at <= now()-interval '15 minutes' and i.object_version is not null and not exists (
        select from public."StoredFiles" f join public."ProformAttachments" a on a."StoredFileId"=f."Id"
        where f."RelativePath"=i.object_path and f."Id"=i.file_id and f."IsActive"
        and f."Purpose"='QuotationAttachment' and f."CompanyId"=i.company_id and a."ProformId"=i.quote_id)
    on conflict (object_id,object_version) do nothing;
    -- An in-flight upload can acquire a valid link after discovery.
    update attachment_ops.cases c set closed_at=now(), last_result='linked'
    where c.origin is null and c.closed_at is null and exists (
        select from public."ProformAttachments" a join public."StoredFiles" f on a."StoredFileId"=f."Id"
        where f."Id"=c.file_id and f."RelativePath"=c.object_path and f."IsActive"
          and f."Purpose"='QuotationAttachment' and replace(a."ProformId"::text,'-','')=split_part(c.object_path,'/',3));
    delete from attachment_ops.runs where scheduled_at<now()-interval '90 days';
end $$;

create function attachment_ops.decide(case_id uuid, action text, actor uuid)
returns boolean language plpgsql set search_path='' as $$
declare item attachment_ops.cases;
begin
    select * into item from attachment_ops.cases where id=case_id for update;
    if not found or actor is null or item.origin is not null or item.closed_at is not null then return false; end if;
    perform pg_advisory_xact_lock(hashtextextended(item.file_id::text,0));
    if not exists (
        select from attachment_ops.review where id=case_id and (
            (action='approve' and status='review' and eligible_at<=now())
            or (action='keep' and status='review') or (action='reopen' and status='kept')
        )) then return false; end if;
    update attachment_ops.cases set kept=(action='keep'), reviewer=actor, reviewed_at=now(),
        origin=case when action='approve' then 'admin' end where id=case_id;
    return true;
end $$;
