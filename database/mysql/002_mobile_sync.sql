USE lead_orbit_crm;

ALTER TABLE leads
  ADD COLUMN client_record_id VARCHAR(64) NULL AFTER id,
  ADD UNIQUE KEY uq_leads_org_client (organization_id, client_record_id);

ALTER TABLE solar_quotations
  ADD COLUMN client_record_id VARCHAR(64) NULL AFTER id,
  MODIFY lead_id CHAR(36) NULL,
  ADD UNIQUE KEY uq_quotes_org_client (organization_id, client_record_id);

ALTER TABLE customer_profiles
  ADD COLUMN client_record_id VARCHAR(64) NULL AFTER id,
  ADD COLUMN version BIGINT NOT NULL DEFAULT 1,
  ADD COLUMN deleted_at DATETIME(6) NULL,
  ADD UNIQUE KEY uq_profiles_org_client (organization_id, client_record_id);

-- Development identities match DevelopmentSessionService. Production identity
-- provisioning must create its own organization/users with maintained password hashing.
INSERT IGNORE INTO organizations (id, name)
VALUES ('10000000-0000-0000-0000-000000000001', 'Lead Orbit Development');

INSERT IGNORE INTO users
  (id, organization_id, email, normalized_email, full_name, password_hash,
   password_salt, role, email_verified_at, security_stamp, created_at, updated_at)
VALUES
  ('20000000-0000-0000-0000-000000000001',
   '10000000-0000-0000-0000-000000000001',
   'demo@leadorbit.local', 'DEMO@LEADORBIT.LOCAL', 'Demo Sales Manager',
   X'00', X'00', 'SalesManager', UTC_TIMESTAMP(6),
   REPEAT('0', 64), UTC_TIMESTAMP(6), UTC_TIMESTAMP(6));
