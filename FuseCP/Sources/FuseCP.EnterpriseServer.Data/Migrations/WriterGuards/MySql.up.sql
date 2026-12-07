-- FUSECP:STATEMENT
INSERT IGNORE INTO `ServerCertificateConfigurationStates` (`ServerID`, `ConfigurationIdentity`)
SELECT s.`ServerID`, UUID()
FROM `Servers` s;
-- FUSECP:STATEMENT
CREATE PROCEDURE `fusecp_guard_server_certificate_server`(
	IN p_server_id INT,
	IN p_config_changed BOOLEAN,
	IN p_pin_changed BOOLEAN,
	IN p_deleting BOOLEAN
)
BEGIN
	DECLARE v_blocked INT DEFAULT 0;
	UPDATE `ServerCertificateConfigurationStates`
	SET `ConfigurationIdentity` = `ConfigurationIdentity`
	WHERE `ServerID` = p_server_id;
	SELECT EXISTS (
		SELECT 1 FROM `ServerCertificateOperations` o
		WHERE o.`ServerID` = p_server_id AND o.`Kind` <> 'Configuration:Writing'
			AND (p_deleting OR p_config_changed OR
				(p_pin_changed AND o.`Kind` NOT LIKE '%:PinUpdate'
					AND o.`Kind` NOT LIKE '%:Completing'))
	) INTO v_blocked;
	IF v_blocked = 1 THEN
		SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Server certificate operation blocks Server configuration changes';
	END IF;
	IF p_config_changed THEN
		UPDATE `ServerCertificateConfigurationStates`
		SET `ConfigurationIdentity` = UUID()
		WHERE `ServerID` = p_server_id;
	END IF;
	IF p_deleting THEN
		DELETE FROM `ServerCertificateConfigurationStates` WHERE `ServerID` = p_server_id;
	END IF;
END;
-- FUSECP:STATEMENT
CREATE PROCEDURE `fusecp_guard_server_certificate_services`(IN p_old_server_id INT, IN p_new_server_id INT)
BEGIN
	DECLARE v_blocked INT DEFAULT 0;
	UPDATE `ServerCertificateConfigurationStates` c
	SET c.`ConfigurationIdentity` = c.`ConfigurationIdentity`
	WHERE c.`ServerID` IN (p_old_server_id, p_new_server_id);
	SELECT EXISTS (
		SELECT 1 FROM `ServerCertificateOperations` o
		WHERE o.`ServerID` IN (p_old_server_id, p_new_server_id)
			AND o.`Kind` <> 'Configuration:Writing'
	) INTO v_blocked;
	IF v_blocked = 1 THEN
		SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Server certificate operation blocks service changes';
	END IF;
	UPDATE `ServerCertificateConfigurationStates` c
	SET c.`ConfigurationIdentity` = UUID()
	WHERE c.`ServerID` IN (p_old_server_id, p_new_server_id);
END;
-- FUSECP:STATEMENT
CREATE PROCEDURE `fusecp_guard_server_certificate_service_properties`(IN p_old_service_id INT, IN p_new_service_id INT)
BEGIN
	DECLARE v_blocked INT DEFAULT 0;
	UPDATE `ServerCertificateConfigurationStates` c
	JOIN `Services` s ON s.`ServerID` = c.`ServerID`
	SET c.`ConfigurationIdentity` = c.`ConfigurationIdentity`
	WHERE s.`ServiceID` IN (p_old_service_id, p_new_service_id);
	SELECT EXISTS (
		SELECT 1 FROM `Services` s
		JOIN `ServerCertificateOperations` o ON o.`ServerID` = s.`ServerID`
		WHERE s.`ServiceID` IN (p_old_service_id, p_new_service_id)
			AND o.`Kind` <> 'Configuration:Writing'
	) INTO v_blocked;
	IF v_blocked = 1 THEN
		SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Server certificate operation blocks service setting changes';
	END IF;
	UPDATE `ServerCertificateConfigurationStates` c
	JOIN `Services` s ON s.`ServerID` = c.`ServerID`
	SET c.`ConfigurationIdentity` = UUID()
	WHERE s.`ServiceID` IN (p_old_service_id, p_new_service_id);
END;
-- FUSECP:STATEMENT
CREATE PROCEDURE `fusecp_guard_server_certificate_providers`(IN p_old_provider_id INT, IN p_new_provider_id INT)
BEGIN
	DECLARE v_blocked INT DEFAULT 0;
	UPDATE `ServerCertificateConfigurationStates` c
	JOIN `Services` s ON s.`ServerID` = c.`ServerID`
	SET c.`ConfigurationIdentity` = c.`ConfigurationIdentity`
	WHERE s.`ProviderID` IN (p_old_provider_id, p_new_provider_id);
	SELECT EXISTS (
		SELECT 1 FROM `Services` s
		JOIN `ServerCertificateOperations` o ON o.`ServerID` = s.`ServerID`
		WHERE s.`ProviderID` IN (p_old_provider_id, p_new_provider_id)
			AND o.`Kind` <> 'Configuration:Writing'
	) INTO v_blocked;
	IF v_blocked = 1 THEN
		SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Server certificate operation blocks provider changes';
	END IF;
	UPDATE `ServerCertificateConfigurationStates` c
	JOIN `Services` s ON s.`ServerID` = c.`ServerID`
	SET c.`ConfigurationIdentity` = UUID()
	WHERE s.`ProviderID` IN (p_old_provider_id, p_new_provider_id);
END;
-- FUSECP:STATEMENT
CREATE PROCEDURE `fusecp_guard_server_certificate_groups`(IN p_old_group_id INT, IN p_new_group_id INT)
BEGIN
	DECLARE v_blocked INT DEFAULT 0;
	UPDATE `ServerCertificateConfigurationStates` c
	JOIN `Services` s ON s.`ServerID` = c.`ServerID`
	JOIN `Providers` p ON p.`ProviderID` = s.`ProviderID`
	SET c.`ConfigurationIdentity` = c.`ConfigurationIdentity`
	WHERE p.`GroupID` IN (p_old_group_id, p_new_group_id);
	SELECT EXISTS (
		SELECT 1 FROM `Providers` p
		JOIN `Services` s ON s.`ProviderID` = p.`ProviderID`
		JOIN `ServerCertificateOperations` o ON o.`ServerID` = s.`ServerID`
		WHERE p.`GroupID` IN (p_old_group_id, p_new_group_id)
			AND o.`Kind` <> 'Configuration:Writing'
	) INTO v_blocked;
	IF v_blocked = 1 THEN
		SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Server certificate operation blocks provider group changes';
	END IF;
	UPDATE `ServerCertificateConfigurationStates` c
	JOIN `Services` s ON s.`ServerID` = c.`ServerID`
	JOIN `Providers` p ON p.`ProviderID` = s.`ProviderID`
	SET c.`ConfigurationIdentity` = UUID()
	WHERE p.`GroupID` IN (p_old_group_id, p_new_group_id);
END;
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Servers_Insert`
AFTER INSERT ON `Servers`
FOR EACH ROW
	INSERT IGNORE INTO `ServerCertificateConfigurationStates` (`ServerID`, `ConfigurationIdentity`)
	VALUES (NEW.`ServerID`, UUID());
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Servers_Update`
BEFORE UPDATE ON `Servers`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_server`(
		OLD.`ServerID`,
		NOT (NEW.`ServerID` <=> OLD.`ServerID`
			AND NEW.`ServerName` <=> OLD.`ServerName`
			AND NEW.`ServerUrl` <=> OLD.`ServerUrl`
			AND NEW.`Password` <=> OLD.`Password`
			AND NEW.`Comments` <=> OLD.`Comments`
			AND NEW.`VirtualServer` <=> OLD.`VirtualServer`
			AND NEW.`InstantDomainAlias` <=> OLD.`InstantDomainAlias`
			AND NEW.`PrimaryGroupID` <=> OLD.`PrimaryGroupID`
			AND NEW.`ADRootDomain` <=> OLD.`ADRootDomain`
			AND NEW.`ADUsername` <=> OLD.`ADUsername`
			AND NEW.`ADPassword` <=> OLD.`ADPassword`
			AND NEW.`ADAuthenticationType` <=> OLD.`ADAuthenticationType`
			AND NEW.`ADEnabled` <=> OLD.`ADEnabled`
			AND NEW.`ADParentDomain` <=> OLD.`ADParentDomain`
			AND NEW.`ADParentDomainController` <=> OLD.`ADParentDomainController`
			AND NEW.`OSPlatform` <=> OLD.`OSPlatform`
			AND NEW.`IsCore` <=> OLD.`IsCore`
			AND NEW.`PasswordIsSHA256` <=> OLD.`PasswordIsSHA256`),
		NOT (NEW.`CertificateFingerprint` <=> OLD.`CertificateFingerprint`),
		FALSE);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Servers_Delete`
BEFORE DELETE ON `Servers`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_server`(OLD.`ServerID`, FALSE, FALSE, TRUE);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Services_Insert`
BEFORE INSERT ON `Services`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_services`(NULL, NEW.`ServerID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Services_Update`
BEFORE UPDATE ON `Services`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_services`(OLD.`ServerID`, NEW.`ServerID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Services_Delete`
BEFORE DELETE ON `Services`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_services`(OLD.`ServerID`, NULL);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ServiceProperties_Insert`
BEFORE INSERT ON `ServiceProperties`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_service_properties`(NULL, NEW.`ServiceID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ServiceProperties_Update`
BEFORE UPDATE ON `ServiceProperties`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_service_properties`(OLD.`ServiceID`, NEW.`ServiceID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ServiceProperties_Delete`
BEFORE DELETE ON `ServiceProperties`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_service_properties`(OLD.`ServiceID`, NULL);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Providers_Update`
BEFORE UPDATE ON `Providers`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_providers`(OLD.`ProviderID`, NEW.`ProviderID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_Providers_Delete`
BEFORE DELETE ON `Providers`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_providers`(OLD.`ProviderID`, NULL);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ServiceDefaults_Insert`
BEFORE INSERT ON `ServiceDefaultProperties`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_providers`(NULL, NEW.`ProviderID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ServiceDefaults_Update`
BEFORE UPDATE ON `ServiceDefaultProperties`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_providers`(OLD.`ProviderID`, NEW.`ProviderID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ServiceDefaults_Delete`
BEFORE DELETE ON `ServiceDefaultProperties`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_providers`(OLD.`ProviderID`, NULL);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ResourceGroups_Update`
BEFORE UPDATE ON `ResourceGroups`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_groups`(OLD.`GroupID`, NEW.`GroupID`);
-- FUSECP:STATEMENT
CREATE TRIGGER `TR_ServerCertificate_ResourceGroups_Delete`
BEFORE DELETE ON `ResourceGroups`
FOR EACH ROW
	CALL `fusecp_guard_server_certificate_groups`(OLD.`GroupID`, NULL);
