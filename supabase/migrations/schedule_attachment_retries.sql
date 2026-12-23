create extension if not exists pg_cron;
create extension if not exists pg_net with schema extensions;

-- This is the project's public anon JWT. Never use a privileged credential for pg_net.
create table attachment_ops.config (
    singleton boolean primary key default true check (singleton),
    project_url text not null check (project_url ~ '^https://[a-z0-9]+[.]supabase[.]co$'),
    anon_key text not null
);

create function attachment_ops.dispatch(dry boolean default false)
returns uuid language plpgsql set search_path='' as $$
declare
    settings attachment_ops.config;
    job attachment_ops.runs;
    req bigint;
begin
    perform attachment_ops.scan();
    if not dry and not exists(select from attachment_ops.due) then return null; end if;
    select * into strict settings from attachment_ops.config;
    insert into attachment_ops.runs(dry_run) values(dry) returning * into job;
    select net.http_post(
        url:=settings.project_url || '/functions/v1/attachment-retries',
        headers:=jsonb_build_object('Content-Type','application/json',
            'Authorization','Bearer ' || settings.anon_key,'x-job-ticket',job.ticket::text),
        body:='{}'::jsonb, timeout_milliseconds:=100000
    ) into req;
    update attachment_ops.runs set request_id=req where id=job.id;
    return job.id;
end $$;
revoke all on schema attachment_ops from anon, authenticated, service_role;
revoke all on all functions in schema attachment_ops from public, anon, authenticated, service_role;
revoke all on all tables in schema attachment_ops from public, anon, authenticated, service_role;
