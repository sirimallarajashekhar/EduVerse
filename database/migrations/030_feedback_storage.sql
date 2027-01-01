-- Feedback mail account and a copy of every feedback message. The cipher columns are AES-256-GCM, encrypted
-- by the API with Encryption:Key, which is never stored here. Without that key they cannot be read.
CREATE TABLE IF NOT EXISTS platform_feedback_mail (
  id TINYINT UNSIGNED NOT NULL PRIMARY KEY,
  settings_cipher VARBINARY(4096) NOT NULL,
  updated_by CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  updated_utc DATETIME(6) NOT NULL,
  CONSTRAINT fk_feedback_mail_operator FOREIGN KEY (updated_by) REFERENCES identity_users(id),
  CONSTRAINT chk_feedback_mail_single CHECK (id=1)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE IF NOT EXISTS feedback_messages (
  id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
  tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  -- Institution name, sender name and email, type and message.
  content_cipher BLOB NOT NULL,
  delivery VARCHAR(8) NOT NULL DEFAULT 'STORED',
  created_utc DATETIME(6) NOT NULL,
  KEY ix_feedback_created (created_utc),
  CONSTRAINT fk_feedback_tenant FOREIGN KEY (tenant_id) REFERENCES tenants(id),
  CONSTRAINT chk_feedback_delivery CHECK (delivery IN ('STORED','EMAIL','FOLDER'))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

INSERT INTO schema_migrations(version) VALUES ('030_feedback_storage')
ON DUPLICATE KEY UPDATE version=VALUES(version);
