-- FUSECP:STATEMENT
INSERT INTO "ServerCertificateConfigurationStates" ("ServerID", "ConfigurationIdentity")
SELECT s."ServerID",
	lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
FROM "Servers" s
WHERE NOT EXISTS (
	SELECT 1 FROM "ServerCertificateConfigurationStates" c WHERE c."ServerID" = s."ServerID");
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Servers_Insert"
AFTER INSERT ON "Servers"
BEGIN
	INSERT OR IGNORE INTO "ServerCertificateConfigurationStates" ("ServerID", "ConfigurationIdentity")
	VALUES (NEW."ServerID", lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6))));
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Servers_UpdateGuard"
BEFORE UPDATE ON "Servers"
WHEN EXISTS (
	SELECT 1 FROM "ServerCertificateOperations" o
	WHERE o."ServerID" = OLD."ServerID" AND o."Kind" <> 'Configuration:Writing'
	AND (
		NEW."ServerID" IS NOT OLD."ServerID" OR
		NEW."ServerName" IS NOT OLD."ServerName" OR
		NEW."ServerUrl" IS NOT OLD."ServerUrl" OR
		NEW."Password" IS NOT OLD."Password" OR
		NEW."Comments" IS NOT OLD."Comments" OR
		NEW."VirtualServer" IS NOT OLD."VirtualServer" OR
		NEW."InstantDomainAlias" IS NOT OLD."InstantDomainAlias" OR
		NEW."PrimaryGroupID" IS NOT OLD."PrimaryGroupID" OR
		NEW."ADRootDomain" IS NOT OLD."ADRootDomain" OR
		NEW."ADUsername" IS NOT OLD."ADUsername" OR
		NEW."ADPassword" IS NOT OLD."ADPassword" OR
		NEW."ADAuthenticationType" IS NOT OLD."ADAuthenticationType" OR
		NEW."ADEnabled" IS NOT OLD."ADEnabled" OR
		NEW."ADParentDomain" IS NOT OLD."ADParentDomain" OR
		NEW."ADParentDomainController" IS NOT OLD."ADParentDomainController" OR
		NEW."OSPlatform" IS NOT OLD."OSPlatform" OR
		NEW."IsCore" IS NOT OLD."IsCore" OR
		NEW."PasswordIsSHA256" IS NOT OLD."PasswordIsSHA256" OR
		(NEW."CertificateFingerprint" IS NOT OLD."CertificateFingerprint" AND
			o."Kind" NOT LIKE '%:PinUpdate' AND o."Kind" NOT LIKE '%:Completing')
	))
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks Server configuration changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Servers_DeleteGuard"
BEFORE DELETE ON "Servers"
WHEN EXISTS (
	SELECT 1 FROM "ServerCertificateOperations" o
	WHERE o."ServerID" = OLD."ServerID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks Server deletion');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Servers_UpdateIdentity"
AFTER UPDATE ON "Servers"
WHEN NEW."ServerID" IS NOT OLD."ServerID" OR
	NEW."ServerName" IS NOT OLD."ServerName" OR NEW."ServerUrl" IS NOT OLD."ServerUrl" OR
	NEW."Password" IS NOT OLD."Password" OR NEW."Comments" IS NOT OLD."Comments" OR
	NEW."VirtualServer" IS NOT OLD."VirtualServer" OR NEW."InstantDomainAlias" IS NOT OLD."InstantDomainAlias" OR
	NEW."PrimaryGroupID" IS NOT OLD."PrimaryGroupID" OR NEW."ADRootDomain" IS NOT OLD."ADRootDomain" OR
	NEW."ADUsername" IS NOT OLD."ADUsername" OR NEW."ADPassword" IS NOT OLD."ADPassword" OR
	NEW."ADAuthenticationType" IS NOT OLD."ADAuthenticationType" OR NEW."ADEnabled" IS NOT OLD."ADEnabled" OR
	NEW."ADParentDomain" IS NOT OLD."ADParentDomain" OR
	NEW."ADParentDomainController" IS NOT OLD."ADParentDomainController" OR
	NEW."OSPlatform" IS NOT OLD."OSPlatform" OR NEW."IsCore" IS NOT OLD."IsCore" OR
	NEW."PasswordIsSHA256" IS NOT OLD."PasswordIsSHA256"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" = NEW."ServerID";
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Servers_DeleteIdentity"
AFTER DELETE ON "Servers"
BEGIN
	DELETE FROM "ServerCertificateConfigurationStates" WHERE "ServerID" = OLD."ServerID";
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services_InsertGuard"
BEFORE INSERT ON "Services"
WHEN EXISTS (
	SELECT 1 FROM "ServerCertificateOperations" o
	WHERE o."ServerID" = NEW."ServerID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks service changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services_UpdateGuard"
BEFORE UPDATE ON "Services"
WHEN EXISTS (
	SELECT 1 FROM "ServerCertificateOperations" o
	WHERE o."ServerID" IN (OLD."ServerID", NEW."ServerID") AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks service changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services_DeleteGuard"
BEFORE DELETE ON "Services"
WHEN EXISTS (
	SELECT 1 FROM "ServerCertificateOperations" o
	WHERE o."ServerID" = OLD."ServerID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks service changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services_InsertIdentity"
AFTER INSERT ON "Services"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" = NEW."ServerID";
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services_UpdateIdentity"
AFTER UPDATE ON "Services"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (OLD."ServerID", NEW."ServerID");
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services_DeleteIdentity"
AFTER DELETE ON "Services"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" = OLD."ServerID";
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties_InsertGuard"
BEFORE INSERT ON "ServiceProperties"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ServiceID" = NEW."ServiceID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks service settings changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties_UpdateGuard"
BEFORE UPDATE ON "ServiceProperties"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ServiceID" IN (OLD."ServiceID", NEW."ServiceID") AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks service settings changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties_DeleteGuard"
BEFORE DELETE ON "ServiceProperties"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ServiceID" = OLD."ServiceID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks service settings changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties_InsertIdentity"
AFTER INSERT ON "ServiceProperties"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ServiceID" = NEW."ServiceID");
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties_UpdateIdentity"
AFTER UPDATE ON "ServiceProperties"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ServiceID" IN (OLD."ServiceID", NEW."ServiceID"));
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties_DeleteIdentity"
AFTER DELETE ON "ServiceProperties"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ServiceID" = OLD."ServiceID");
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Providers_UpdateGuard"
BEFORE UPDATE ON "Providers"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ProviderID" IN (OLD."ProviderID", NEW."ProviderID") AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider definition changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Providers_DeleteGuard"
BEFORE DELETE ON "Providers"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ProviderID" = OLD."ProviderID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider definition changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Providers_UpdateIdentity"
AFTER UPDATE ON "Providers"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ProviderID" IN (OLD."ProviderID", NEW."ProviderID"));
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Providers_DeleteIdentity"
AFTER DELETE ON "Providers"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ProviderID" = OLD."ProviderID");
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults_InsertGuard"
BEFORE INSERT ON "ServiceDefaultProperties"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ProviderID" = NEW."ProviderID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider setting changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults_UpdateGuard"
BEFORE UPDATE ON "ServiceDefaultProperties"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ProviderID" IN (OLD."ProviderID", NEW."ProviderID") AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider setting changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults_DeleteGuard"
BEFORE DELETE ON "ServiceDefaultProperties"
WHEN EXISTS (
	SELECT 1 FROM "Services" s JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE s."ProviderID" = OLD."ProviderID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider setting changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults_InsertIdentity"
AFTER INSERT ON "ServiceDefaultProperties"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ProviderID" = NEW."ProviderID");
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults_UpdateIdentity"
AFTER UPDATE ON "ServiceDefaultProperties"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ProviderID" IN (OLD."ProviderID", NEW."ProviderID"));
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults_DeleteIdentity"
AFTER DELETE ON "ServiceDefaultProperties"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (SELECT "ServerID" FROM "Services" WHERE "ProviderID" = OLD."ProviderID");
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ResourceGroups_UpdateGuard"
BEFORE UPDATE ON "ResourceGroups"
WHEN EXISTS (
	SELECT 1 FROM "Services" s
	JOIN "Providers" p ON p."ProviderID" = s."ProviderID"
	JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE p."GroupID" IN (OLD."GroupID", NEW."GroupID") AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider group changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ResourceGroups_DeleteGuard"
BEFORE DELETE ON "ResourceGroups"
WHEN EXISTS (
	SELECT 1 FROM "Services" s
	JOIN "Providers" p ON p."ProviderID" = s."ProviderID"
	JOIN "ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
	WHERE p."GroupID" = OLD."GroupID" AND o."Kind" <> 'Configuration:Writing')
BEGIN
	SELECT RAISE(ABORT, 'Server certificate operation blocks provider group changes');
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ResourceGroups_UpdateIdentity"
AFTER UPDATE ON "ResourceGroups"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (
		SELECT s."ServerID" FROM "Services" s JOIN "Providers" p ON p."ProviderID" = s."ProviderID"
		WHERE p."GroupID" IN (OLD."GroupID", NEW."GroupID"));
END;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ResourceGroups_DeleteIdentity"
AFTER DELETE ON "ResourceGroups"
BEGIN
	UPDATE "ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-' ||
		hex(randomblob(2)) || '-' || hex(randomblob(2)) || '-' || hex(randomblob(6)))
	WHERE "ServerID" IN (
		SELECT s."ServerID" FROM "Services" s JOIN "Providers" p ON p."ProviderID" = s."ProviderID"
		WHERE p."GroupID" = OLD."GroupID");
END;
