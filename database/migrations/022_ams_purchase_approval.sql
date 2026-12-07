-- A purchase must be approved before it can be ordered. DRAFT -> APPROVED -> ORDERED.
-- The status CHECK was unnamed, so look up its generated name before replacing it.
SET @old_check := (
  SELECT cc.CONSTRAINT_NAME
  FROM information_schema.CHECK_CONSTRAINTS cc
  JOIN information_schema.TABLE_CONSTRAINTS tc
    ON tc.CONSTRAINT_SCHEMA=cc.CONSTRAINT_SCHEMA AND tc.CONSTRAINT_NAME=cc.CONSTRAINT_NAME
  WHERE tc.TABLE_SCHEMA=DATABASE() AND tc.TABLE_NAME='ams_purchase_orders'
    AND cc.CHECK_CLAUSE LIKE '%CANCELLED%'
  LIMIT 1);
SET @drop_sql := IF(@old_check IS NULL, 'SELECT 1',
  CONCAT('ALTER TABLE ams_purchase_orders DROP CHECK `', @old_check, '`'));
PREPARE drop_stmt FROM @drop_sql;
EXECUTE drop_stmt;
DEALLOCATE PREPARE drop_stmt;

ALTER TABLE ams_purchase_orders
  ADD COLUMN approved_by VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL AFTER status,
  ADD COLUMN approved_utc DATETIME(6) NULL AFTER approved_by,
  ADD CONSTRAINT fk_ams_po_approver FOREIGN KEY(tenant_id,approved_by)
    REFERENCES tenant_memberships(tenant_id,subject_id),
  ADD CONSTRAINT chk_ams_po_status CHECK(status IN ('DRAFT','APPROVED','ORDERED','CANCELLED'));

INSERT INTO schema_migrations(version) VALUES ('022_ams_purchase_approval')
ON DUPLICATE KEY UPDATE version=VALUES(version);
