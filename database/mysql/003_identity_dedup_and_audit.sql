USE lead_orbit_crm;

CREATE TEMPORARY TABLE lead_identity_canonical AS
SELECT organization_id, LOWER(TRIM(email)) normalized_email, MIN(id) canonical_id
FROM leads
WHERE deleted_at IS NULL AND email IS NOT NULL AND TRIM(email) <> ''
GROUP BY organization_id, LOWER(TRIM(email))
HAVING COUNT(*) > 1;

UPDATE solar_quotations q
JOIN leads duplicate_lead ON duplicate_lead.id = q.lead_id
JOIN lead_identity_canonical canonical
  ON canonical.organization_id = duplicate_lead.organization_id
 AND canonical.normalized_email = LOWER(TRIM(duplicate_lead.email))
SET q.lead_id = canonical.canonical_id
WHERE duplicate_lead.id <> canonical.canonical_id;

UPDATE leads duplicate_lead
JOIN lead_identity_canonical canonical
  ON canonical.organization_id = duplicate_lead.organization_id
 AND canonical.normalized_email = LOWER(TRIM(duplicate_lead.email))
SET duplicate_lead.deleted_at = UTC_TIMESTAMP(6)
WHERE duplicate_lead.id <> canonical.canonical_id;

DROP TEMPORARY TABLE lead_identity_canonical;

ALTER TABLE leads
  ADD COLUMN active_normalized_email VARCHAR(254)
    GENERATED ALWAYS AS (CASE WHEN deleted_at IS NULL THEN LOWER(TRIM(email)) ELSE NULL END) STORED,
  ADD UNIQUE KEY uq_leads_org_active_email (organization_id, active_normalized_email);

CREATE TABLE IF NOT EXISTS audit_events (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
  organization_id CHAR(36) NULL,
  user_id CHAR(36) NULL,
  action VARCHAR(120) NOT NULL,
  entity_type VARCHAR(80) NULL,
  entity_id VARCHAR(64) NULL,
  details JSON NULL,
  occurred_at DATETIME(6) NOT NULL,
  INDEX ix_audit_org_time (organization_id, occurred_at),
  INDEX ix_audit_user_time (user_id, occurred_at)
) ENGINE=InnoDB;
