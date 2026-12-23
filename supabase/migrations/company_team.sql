-- Additive. Existing users, tokens and company records are left intact.
create schema company_team;
revoke all on schema company_team from public;
create table company_team.invitations (
    id uuid primary key default gen_random_uuid(),
    company_id uuid not null references public."Companies"("Id"),
    invited_by uuid not null references public."Users"("Id"),
    email varchar(200) not null check (email=lower(btrim(email))),
    role_name text not null check (role_name in ('Admin','Employee')),
    token_hash varchar(64) unique,
    expires_at timestamptz not null,
    closed_at timestamptz
);
create unique index company_pending_email on company_team.invitations(company_id,email)
    where closed_at is null;
alter table company_team.invitations enable row level security;
revoke all on company_team.invitations from public;
do $$
begin
    if exists(select from pg_roles where rolname='anon') then
        revoke all on schema company_team from anon, authenticated;
        revoke all on company_team.invitations from anon, authenticated;
    end if;
end $$;

-- Login and password recovery identify a single account by email, without a tenant selector.
create unique index "IX_Users_NormalizedLoginEmail" on public."Users" (lower(btrim("Email")));
