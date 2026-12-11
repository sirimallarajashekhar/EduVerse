-- Outbound messaging: email copies of in-app notifications. Off for every institution until its
-- administrator turns it on. SMS and WhatsApp are reserved channel names with no sender yet.
CREATE TABLE IF NOT EXISTS messaging_settings (
  tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
  email_enabled BOOLEAN NOT NULL DEFAULT FALSE,
  email_enabled_utc DATETIME(6) NULL,
  updated_by VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  CONSTRAINT fk_messaging_tenant FOREIGN KEY (tenant_id) REFERENCES tenants(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE IF NOT EXISTS message_opt_outs (
  tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  subject_id VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  channel VARCHAR(8) NOT NULL,
  created_utc DATETIME(6) NOT NULL,
  PRIMARY KEY (tenant_id,subject_id,channel),
  CONSTRAINT fk_opt_out_member FOREIGN KEY (tenant_id,subject_id)
    REFERENCES tenant_memberships(tenant_id,subject_id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE IF NOT EXISTS outbound_messages (
  id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
  tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  channel VARCHAR(8) NOT NULL,
  notification_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  recipient_subject VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  recipient_address VARCHAR(254) NOT NULL,
  subject VARCHAR(160) NOT NULL,
  -- Empty for private messages, which are only announced, never copied.
  body VARCHAR(1000) NOT NULL,
  status VARCHAR(8) NOT NULL DEFAULT 'PENDING',
  attempts INT NOT NULL DEFAULT 0,
  next_attempt_utc DATETIME(6) NOT NULL,
  last_error VARCHAR(300) NULL,
  created_utc DATETIME(6) NOT NULL,
  sent_utc DATETIME(6) NULL,
  UNIQUE KEY uq_outbound_once (notification_id,channel),
  KEY ix_outbound_due (status,next_attempt_utc),
  KEY ix_outbound_tenant (tenant_id,created_utc),
  CONSTRAINT fk_outbound_tenant FOREIGN KEY (tenant_id) REFERENCES tenants(id),
  CONSTRAINT chk_outbound_channel CHECK (channel IN ('EMAIL','SMS','WHATSAPP')),
  CONSTRAINT chk_outbound_status CHECK (status IN ('PENDING','SENT','TEST','FAILED','SKIPPED'))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- Notification times were stored in the database server's local time but read as UTC. The offset is
-- zero on a UTC server. New rows are written in UTC by the application.
UPDATE learning_notifications
SET delivered_utc=delivered_utc - INTERVAL TIMESTAMPDIFF(MINUTE,UTC_TIMESTAMP(),NOW()) MINUTE;

ALTER TABLE learning_notifications ADD KEY ix_notification_delivered (delivered_utc);

INSERT INTO schema_migrations(version) VALUES ('024_messaging')
ON DUPLICATE KEY UPDATE version=VALUES(version);
