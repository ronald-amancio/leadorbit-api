CREATE DATABASE IF NOT EXISTS lead_orbit_crm
  CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
USE lead_orbit_crm;

CREATE TABLE organizations (
  id CHAR(36) PRIMARY KEY,
  name VARCHAR(160) NOT NULL,
  created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
  updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6)
) ENGINE=InnoDB;

CREATE TABLE users (
  id CHAR(36) PRIMARY KEY,
  organization_id CHAR(36) NOT NULL,
  email VARCHAR(254) NOT NULL,
  normalized_email VARCHAR(254) NOT NULL,
  full_name VARCHAR(120) NOT NULL,
  password_hash VARBINARY(255) NOT NULL,
  password_salt VARBINARY(64) NOT NULL,
  role ENUM('Customer','SalesRepresentative','SalesManager','Administrator') NOT NULL DEFAULT 'Customer',
  email_verified_at DATETIME(6),
  qr_payload_hash BINARY(32),
  failed_login_count INT NOT NULL DEFAULT 0,
  locked_until DATETIME(6),
  security_stamp CHAR(64) NOT NULL,
  created_at DATETIME(6) NOT NULL,
  updated_at DATETIME(6) NOT NULL,
  UNIQUE KEY uq_users_email (normalized_email),
  CONSTRAINT fk_users_org FOREIGN KEY (organization_id) REFERENCES organizations(id)
) ENGINE=InnoDB;

CREATE TABLE email_verification_codes (
  id CHAR(48) PRIMARY KEY,
  user_id CHAR(36),
  normalized_email VARCHAR(254) NOT NULL,
  code_hash BINARY(32) NOT NULL,
  expires_at DATETIME(6) NOT NULL,
  failed_attempts TINYINT NOT NULL DEFAULT 0,
  consumed_at DATETIME(6),
  created_at DATETIME(6) NOT NULL,
  INDEX ix_codes_email_expiry (normalized_email, expires_at),
  CONSTRAINT fk_codes_user FOREIGN KEY (user_id) REFERENCES users(id)
) ENGINE=InnoDB;

CREATE TABLE customer_profiles (
  id CHAR(36) PRIMARY KEY,
  user_id CHAR(36) NOT NULL,
  organization_id CHAR(36) NOT NULL,
  phone VARCHAR(40),
  service_address VARCHAR(500),
  company VARCHAR(160),
  profile_image_key VARCHAR(500),
  qr_payload_encrypted VARBINARY(1024),
  created_at DATETIME(6) NOT NULL,
  updated_at DATETIME(6) NOT NULL,
  UNIQUE KEY uq_profile_user (user_id),
  CONSTRAINT fk_profiles_user FOREIGN KEY (user_id) REFERENCES users(id),
  CONSTRAINT fk_profiles_org FOREIGN KEY (organization_id) REFERENCES organizations(id)
) ENGINE=InnoDB;

CREATE TABLE passkey_credentials (
  id BINARY(32) PRIMARY KEY,
  user_id CHAR(36) NOT NULL,
  public_key VARBINARY(2048) NOT NULL,
  sign_count BIGINT UNSIGNED NOT NULL DEFAULT 0,
  transports VARCHAR(255),
  device_name VARCHAR(160),
  created_at DATETIME(6) NOT NULL,
  last_used_at DATETIME(6),
  CONSTRAINT fk_passkeys_user FOREIGN KEY (user_id) REFERENCES users(id)
) ENGINE=InnoDB;

CREATE TABLE leads (
  id CHAR(36) PRIMARY KEY,
  organization_id CHAR(36) NOT NULL,
  customer_user_id CHAR(36),
  first_name VARCHAR(100) NOT NULL,
  last_name VARCHAR(100) NOT NULL,
  email VARCHAR(254),
  phone VARCHAR(40),
  company VARCHAR(160),
  status TINYINT NOT NULL DEFAULT 0,
  source VARCHAR(80) NOT NULL,
  version BIGINT UNSIGNED NOT NULL DEFAULT 1,
  deleted_at DATETIME(6),
  created_at DATETIME(6) NOT NULL,
  updated_at DATETIME(6) NOT NULL,
  INDEX ix_leads_org_updated (organization_id, updated_at),
  CONSTRAINT fk_leads_org FOREIGN KEY (organization_id) REFERENCES organizations(id),
  CONSTRAINT fk_leads_customer FOREIGN KEY (customer_user_id) REFERENCES users(id)
) ENGINE=InnoDB;

CREATE TABLE solar_quotations (
  id CHAR(64) PRIMARY KEY,
  organization_id CHAR(36) NOT NULL,
  lead_id CHAR(36) NOT NULL,
  created_by_user_id CHAR(36) NOT NULL,
  title VARCHAR(240) NOT NULL,
  monthly_kwh DECIMAL(12,3) NOT NULL,
  market VARCHAR(100) NOT NULL,
  system_type VARCHAR(80) NOT NULL,
  solar_array_kw DECIMAL(10,3) NOT NULL,
  panel_count INT NOT NULL,
  inverter_kw DECIMAL(10,3) NOT NULL,
  battery_kwh DECIMAL(10,3) NOT NULL,
  estimated_low DECIMAL(14,2) NOT NULL,
  estimated_high DECIMAL(14,2) NOT NULL,
  currency CHAR(3) NOT NULL,
  monthly_savings DECIMAL(14,2) NOT NULL,
  diy BOOLEAN NOT NULL DEFAULT FALSE,
  version BIGINT UNSIGNED NOT NULL DEFAULT 1,
  deleted_at DATETIME(6),
  created_at DATETIME(6) NOT NULL,
  updated_at DATETIME(6) NOT NULL,
  INDEX ix_quotes_org_updated (organization_id, updated_at),
  INDEX ix_quotes_lead (lead_id),
  CONSTRAINT fk_quotes_org FOREIGN KEY (organization_id) REFERENCES organizations(id),
  CONSTRAINT fk_quotes_lead FOREIGN KEY (lead_id) REFERENCES leads(id),
  CONSTRAINT fk_quotes_user FOREIGN KEY (created_by_user_id) REFERENCES users(id)
) ENGINE=InnoDB;

CREATE TABLE sync_change_log (
  sequence_id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
  organization_id CHAR(36) NOT NULL,
  entity_type VARCHAR(50) NOT NULL,
  entity_id VARCHAR(64) NOT NULL,
  operation ENUM('upsert','delete') NOT NULL,
  entity_version BIGINT UNSIGNED NOT NULL,
  changed_at DATETIME(6) NOT NULL,
  INDEX ix_sync_org_sequence (organization_id, sequence_id),
  CONSTRAINT fk_sync_org FOREIGN KEY (organization_id) REFERENCES organizations(id)
) ENGINE=InnoDB;
