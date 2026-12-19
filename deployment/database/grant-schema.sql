-- Run with psql as postgres. Only the two dedicated application databases are affected.
\set ON_ERROR_STOP on

\connect laptopdiagnostics_dev
BEGIN;
CREATE SCHEMA IF NOT EXISTS laptopdiagnostics AUTHORIZATION ld_dev;
REVOKE ALL ON SCHEMA public FROM PUBLIC, ld_dev, ld_test;
REVOKE ALL ON SCHEMA laptopdiagnostics FROM PUBLIC, ld_test;
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_namespace WHERE nspname = 'laptopdiagnostics'
                   AND nspowner = 'ld_dev'::regrole)
       OR EXISTS (SELECT FROM pg_roles WHERE rolname = 'ld_dev' AND rolsuper)
       OR has_schema_privilege('ld_dev', 'public', 'USAGE,CREATE') THEN
        RAISE EXCEPTION 'Unexpected owner or permissions in laptopdiagnostics_dev';
    END IF;
END $$;
COMMIT;

\connect laptopdiagnostics_test
BEGIN;
CREATE SCHEMA IF NOT EXISTS laptopdiagnostics AUTHORIZATION ld_test;
REVOKE ALL ON SCHEMA public FROM PUBLIC, ld_dev, ld_test;
REVOKE ALL ON SCHEMA laptopdiagnostics FROM PUBLIC, ld_dev;
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_namespace WHERE nspname = 'laptopdiagnostics'
                   AND nspowner = 'ld_test'::regrole)
       OR EXISTS (SELECT FROM pg_roles WHERE rolname = 'ld_test' AND rolsuper)
       OR has_schema_privilege('ld_test', 'public', 'USAGE,CREATE') THEN
        RAISE EXCEPTION 'Unexpected owner or permissions in laptopdiagnostics_test';
    END IF;
END $$;
COMMIT;
