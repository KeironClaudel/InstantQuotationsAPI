-- Run only in a disposable, empty PostgreSQL database, with psql -v ON_ERROR_STOP=1.
begin;
create schema storage;
create table public."Proforms" ("Id" uuid primary key, "CompanyId" uuid, "Number" text);
create table storage.buckets (id text primary key, public boolean);
create table storage.objects (bucket_id text, name text, id uuid default gen_random_uuid(), version text default 'v1',
  created_at timestamptz default now(), updated_at timestamptz default now(), metadata jsonb default '{"size":123}', primary key(bucket_id,name));
create table public."StoredFiles" ("Id" uuid primary key, "CompanyId" uuid, "Purpose" text, "RelativePath" text, "IsActive" boolean);
create table public."ProformAttachments" ("StoredFileId" uuid unique, "ProformId" uuid);
create table public."CompanySettings" ("LogoStoredFileId" uuid);
create table public."Companies" ("Id" uuid primary key, "Name" text);
insert into storage.buckets values ('quotation-attachments',false), ('logos',false);
\ir ../migrations/attachment_review.sql

do $test$
declare
    company uuid := gen_random_uuid(); quote uuid := gen_random_uuid(); file_id uuid := gen_random_uuid();
    base text := replace(company::text, '-', '') || '/' || repeat('b',32) || '/' || replace(quote::text, '-', '') || '/';
    path text := base || replace(file_id::text, '-', '') || '.jpg';
    stranger text := base || repeat('d',32) || '.png';
    candidate uuid;
begin
    insert into storage.objects(bucket_id,name) values ('quotation-attachments',path), ('quotation-attachments',stranger), ('logos',stranger);
    insert into "StoredFiles" values(file_id,company,'QuotationAttachment',path,true);
    insert into "ProformAttachments" values(file_id,quote);
    perform attachment_ops.scan();
    assert not exists(select from attachment_ops.review), 'ignore in-flight uploads';
    update storage.objects set created_at=now()-interval '1 hour';
    perform attachment_ops.scan();
    assert (select count(*)=1 from attachment_ops.review), 'only the unknown object belongs in review';
    select id into strict candidate from attachment_ops.review where object_path=stranger;
    assert not attachment_ops.decide(candidate,'approve',gen_random_uuid()), 'seven day grace period';
    update attachment_ops.cases set first_seen=now()-interval '8 days';
    assert not exists(select from attachment_ops.due), 'age alone must not grant permission';
    assert attachment_ops.decide(candidate,'keep',gen_random_uuid());
    assert not attachment_ops.decide(candidate,'approve',gen_random_uuid());
    assert attachment_ops.decide(candidate,'reopen',gen_random_uuid());
    assert attachment_ops.decide(candidate,'approve',gen_random_uuid());
    assert (select count(*)=1 from attachment_ops.due);
    assert (select count(*)=1 from attachment_ops.claim_next());
    assert not exists(select from attachment_ops.claim_next()), 'no second claim';
    update attachment_ops.cases set last_attempt=now()-interval '1 day';
    assert exists(select from attachment_ops.due), 'retry after cooldown';
    update storage.objects set version='v2' where name=stranger;
    assert not exists(select from attachment_ops.due), 'version changed';
    perform attachment_ops.scan();
    assert (select count(*)=1 from attachment_ops.review where status='review');
    stranger := base || repeat('c',32) || '.png';
    insert into storage.objects(bucket_id,name,created_at) values('quotation-attachments',stranger,now()-interval '1 hour');
    perform attachment_ops.scan();
    select id into strict candidate from attachment_ops.review where object_path=stranger;
    update attachment_ops.cases set first_seen=now()-interval '8 days' where id=candidate;
    insert into "CompanySettings" values(repeat('c',32)::uuid);
    assert not attachment_ops.decide(candidate,'approve',gen_random_uuid()), 'protect referenced logos';
    delete from "CompanySettings";
    insert into "StoredFiles" values(repeat('c',32)::uuid,company,'QuotationAttachment',stranger,true);
    insert into "ProformAttachments" values(repeat('c',32)::uuid,quote);
    assert not attachment_ops.decide(candidate,'approve',gen_random_uuid()), 'link appeared after scan';
    perform attachment_ops.scan();
    assert not exists(select from attachment_ops.review where id=candidate), 'linked upload leaves review';
    begin
        delete from "ProformAttachments";
        raise exception 'rollback';
    exception when raise_exception then null;
    end;
    assert not exists(select from attachment_ops.cases where object_path=path), 'failed edit';
    delete from "ProformAttachments" where "StoredFileId"=file_id;
    assert not exists(select from attachment_ops.eligible), 'active file must be protected';
    update "StoredFiles" set "IsActive"=false where "Id"=file_id;
    assert (select count(*)=1 from attachment_ops.eligible), 'confirmed removal';
    assert not exists(select from attachment_ops.due), 'wait before retry';
    update attachment_ops.cases set first_seen=now()-interval '8 days' where object_path=path;
    assert (select count(*)=1 from attachment_ops.due);
    begin
        insert into "ProformAttachments" values(file_id,quote);
        raise exception 'reattachment should have been blocked';
    exception when check_violation then null;
    end;
    update storage.buckets set public=true;
    assert not exists(select from attachment_ops.due), 'never operate on public buckets';
    update storage.buckets set public=false;
    delete from storage.objects where name=path; -- mock Storage API in this isolated fixture only
    perform attachment_ops.scan();
    assert not exists(select from attachment_ops.due);
    assert exists(select from attachment_ops.cases where object_path=path and closed_at is not null);
    update "ProformAttachments" set "StoredFileId"=gen_random_uuid();
    update "StoredFiles" set "IsActive"=false where "Id"=repeat('c',32)::uuid;
    assert exists(select from attachment_ops.eligible where object_path=stranger and origin='quotation'),
        'explicit replacement after discovery creates a fresh retirement';
    assert not exists(select from attachment_ops.due), 'replacement resets waiting time';
end $test$;
rollback;
