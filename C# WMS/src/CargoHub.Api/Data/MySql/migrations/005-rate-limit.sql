-- Version 4 -> 5: rate limiting (NFR-4). Adds the rate_limit table with one counter per API
-- key, endpoint and time window. No data is changed or removed, and existing tables are never
-- dropped.
--
SET NAMES utf8mb4;
SET time_zone = '+00:00';

DROP PROCEDURE IF EXISTS `check_005_rate_limit`;
DELIMITER //
CREATE PROCEDURE `check_005_rate_limit`()
BEGIN
    IF (SELECT MAX(`version`) FROM `schema_version`) <> 4 THEN
        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Migration 005 needs schema_version 4.';
    END IF;
END //
DELIMITER ;
CALL `check_005_rate_limit`();
DROP PROCEDURE `check_005_rate_limit`;

CREATE TABLE IF NOT EXISTS `rate_limit` (
    `api_key` CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    `endpoint` VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
    `window_start` DATETIME NOT NULL,
    `count` INT UNSIGNED NOT NULL,
    PRIMARY KEY (`api_key`, `endpoint`, `window_start`),
    KEY `ix_rate_limit_window_start` (`window_start`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

UPDATE `schema_version` SET `version` = 5;
