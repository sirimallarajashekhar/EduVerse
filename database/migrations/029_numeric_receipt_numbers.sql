-- Short numeric receipt numbers: year then a six-digit running number per institution, for example 2026000001.
-- Two digits longer than an admission number, so the two are not mistaken for each other.
-- Receipts issued before this migration keep their number, because they are already with families.
CREATE TABLE IF NOT EXISTS finance_receipt_counters (
 tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 receipt_year SMALLINT UNSIGNED NOT NULL,
 last_number INT UNSIGNED NOT NULL,
 PRIMARY KEY (tenant_id,receipt_year),
 CONSTRAINT fk_receipt_counter_tenant FOREIGN KEY (tenant_id) REFERENCES tenants(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

INSERT INTO schema_migrations(version) VALUES ('029_numeric_receipt_numbers')
ON DUPLICATE KEY UPDATE version=VALUES(version);
