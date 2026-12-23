-- Run only after a successful end-to-end test of the worker in this project.
do $$
begin
    if not exists (select from attachment_ops.runs where dry_run and processed=0
        and finished_at>now()-interval '1 day') then
        raise exception 'A successful dry run is required before enabling attachment retries';
    end if;
    perform cron.schedule('quotation-attachment-review','0 8 * * *',
        'select attachment_ops.dispatch(false);');
end $$;
