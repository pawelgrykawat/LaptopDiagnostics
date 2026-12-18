-- Run once in psql as the local cluster administrator, connected to postgres.
-- Use a fresh installation or check existing roles/databases before proceeding.
-- CREATE DATABASE cannot run inside a transaction. No existing objects are reused.
\set ON_ERROR_STOP on

DO $$
BEGIN
    IF EXISTS (SELECT FROM pg_roles WHERE rolname IN ('ld_dev', 'ld_test'))
       OR EXISTS (SELECT FROM pg_database WHERE datname IN ('laptopdiagnostics_dev', 'laptopdiagnostics_test')) THEN
        RAISE EXCEPTION 'A target database or role already exists. Review it before continuing.';
    END IF;
END $$;

CREATE ROLE ld_dev LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE ROLE ld_test LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;

-- Keep database ownership with the administrator. S05.0 only needs a SELECT 1 probe.
CREATE DATABASE laptopdiagnostics_dev;
REVOKE ALL ON DATABASE laptopdiagnostics_dev FROM PUBLIC;
GRANT CONNECT ON DATABASE laptopdiagnostics_dev TO ld_dev;

CREATE DATABASE laptopdiagnostics_test;
REVOKE ALL ON DATABASE laptopdiagnostics_test FROM PUBLIC;
GRANT CONNECT ON DATABASE laptopdiagnostics_test TO ld_test;

-- Use separate passwords. psql prompts without writing plaintext to this script.
\password ld_dev
\password ld_test
