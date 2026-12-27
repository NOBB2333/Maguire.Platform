-- Maguire 控制平面 14 张表补齐属主租户列 owner_tenant_id（已有行归入 platform）
-- 同时为 mg_api_call_log 补齐可空幂等重放响应列 response_body_json
DO $$
DECLARE
    tbl text;
    tables text[] := ARRAY[
        'mg_runtime_connection',
        'mg_data_source',
        'mg_spider_package',
        'mg_service_binding',
        'mg_api_client',
        'mg_api_application',
        'mg_api_key',
        'mg_api_grant',
        'mg_quota_usage',
        'mg_quota_ledger',
        'mg_api_call_log',
        'mg_metric_bucket',
        'mg_alert_rule',
        'mg_alert_incident'
    ];
BEGIN
    FOREACH tbl IN ARRAY tables LOOP
        IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = tbl) THEN
            EXECUTE format('ALTER TABLE %I ADD COLUMN IF NOT EXISTS owner_tenant_id varchar(64)', tbl);
            EXECUTE format('UPDATE %I SET owner_tenant_id = %L WHERE owner_tenant_id IS NULL OR owner_tenant_id = ''''', tbl, 'platform');
            EXECUTE format('ALTER TABLE %I ALTER COLUMN owner_tenant_id SET DEFAULT %L', tbl, 'platform');
            EXECUTE format('ALTER TABLE %I ALTER COLUMN owner_tenant_id SET NOT NULL', tbl);
        END IF;
    END LOOP;

    IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'mg_api_call_log') THEN
        ALTER TABLE mg_api_call_log ADD COLUMN IF NOT EXISTS response_body_json text;
    END IF;
END
$$;
