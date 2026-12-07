-- FUSECP:STATEMENT
INSERT INTO [dbo].[ServerCertificateConfigurationStates] ([ServerID], [ConfigurationIdentity])
SELECT s.[ServerID], NEWID()
FROM [dbo].[Servers] s
WHERE NOT EXISTS (
	SELECT 1 FROM [dbo].[ServerCertificateConfigurationStates] c WHERE c.[ServerID] = s.[ServerID]);
-- FUSECP:STATEMENT
CREATE TRIGGER [dbo].[TR_ServerCertificate_Servers]
ON [dbo].[Servers]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
	SET NOCOUNT ON;

	IF EXISTS (
		SELECT 1
		FROM deleted d
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = d.[ServerID]
		LEFT JOIN inserted i ON i.[ServerID] = d.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing' AND i.[ServerID] IS NULL)
		THROW 51000, 'Server certificate operation blocks Server configuration changes.', 1;

	IF (UPDATE([ServerName]) OR UPDATE([ServerUrl]) OR UPDATE([Password])
		OR UPDATE([Comments]) OR UPDATE([VirtualServer]) OR UPDATE([InstantDomainAlias])
		OR UPDATE([PrimaryGroupID]) OR UPDATE([ADRootDomain]) OR UPDATE([ADUsername])
		OR UPDATE([ADPassword]) OR UPDATE([ADAuthenticationType]) OR UPDATE([ADEnabled])
		OR UPDATE([ADParentDomain]) OR UPDATE([ADParentDomainController]) OR UPDATE([OSPlatform])
		OR UPDATE([IsCore]) OR UPDATE([PasswordIsSHA256]) OR UPDATE([ServerID]))
		AND EXISTS (
			SELECT 1
			FROM deleted d
			JOIN inserted i ON i.[ServerID] = d.[ServerID]
			JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = d.[ServerID]
			WHERE o.[Kind] <> N'Configuration:Writing')
		THROW 51000, 'Server certificate operation blocks Server configuration changes.', 1;

	IF UPDATE([CertificateFingerprint]) AND EXISTS (
		SELECT 1
		FROM deleted d
		JOIN inserted i ON i.[ServerID] = d.[ServerID]
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = d.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing'
			AND o.[Kind] NOT LIKE N'%:PinUpdate'
			AND o.[Kind] NOT LIKE N'%:Completing')
		THROW 51000, 'Server certificate operation blocks Server certificate pin changes.', 1;

	INSERT INTO [dbo].[ServerCertificateConfigurationStates] ([ServerID], [ConfigurationIdentity])
	SELECT i.[ServerID], NEWID()
	FROM inserted i
	LEFT JOIN deleted d ON d.[ServerID] = i.[ServerID]
	WHERE d.[ServerID] IS NULL
		AND NOT EXISTS (SELECT 1 FROM [dbo].[ServerCertificateConfigurationStates] c WHERE c.[ServerID] = i.[ServerID]);

	IF UPDATE([ServerName]) OR UPDATE([ServerUrl]) OR UPDATE([Password]) OR UPDATE([Comments])
		OR UPDATE([VirtualServer]) OR UPDATE([InstantDomainAlias]) OR UPDATE([PrimaryGroupID])
		OR UPDATE([ADRootDomain]) OR UPDATE([ADUsername]) OR UPDATE([ADPassword])
		OR UPDATE([ADAuthenticationType]) OR UPDATE([ADEnabled]) OR UPDATE([ADParentDomain])
		OR UPDATE([ADParentDomainController]) OR UPDATE([OSPlatform]) OR UPDATE([IsCore])
		OR UPDATE([PasswordIsSHA256]) OR UPDATE([ServerID])
		UPDATE c SET [ConfigurationIdentity] = NEWID()
		FROM [dbo].[ServerCertificateConfigurationStates] c
		JOIN inserted i ON i.[ServerID] = c.[ServerID];

		DELETE c
		FROM [dbo].[ServerCertificateConfigurationStates] c
		JOIN deleted d ON d.[ServerID] = c.[ServerID]
		LEFT JOIN inserted i ON i.[ServerID] = d.[ServerID]
		WHERE i.[ServerID] IS NULL;
END;
-- FUSECP:STATEMENT
CREATE TRIGGER [dbo].[TR_ServerCertificate_Services]
ON [dbo].[Services]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (
		SELECT 1 FROM (
			SELECT [ServerID] FROM inserted
			UNION
			SELECT [ServerID] FROM deleted
		) targets
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = targets.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing')
		THROW 51001, 'Server certificate operation blocks service changes.', 1;

	UPDATE c SET [ConfigurationIdentity] = NEWID()
	FROM [dbo].[ServerCertificateConfigurationStates] c
	JOIN (
		SELECT [ServerID] FROM inserted
		UNION
		SELECT [ServerID] FROM deleted
	) targets ON targets.[ServerID] = c.[ServerID];
END;
-- FUSECP:STATEMENT
CREATE TRIGGER [dbo].[TR_ServerCertificate_ServiceProperties]
ON [dbo].[ServiceProperties]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (
		SELECT 1 FROM (
			SELECT [ServiceID] FROM inserted
			UNION
			SELECT [ServiceID] FROM deleted
		) propertyRows
		JOIN [dbo].[Services] s ON s.[ServiceID] = propertyRows.[ServiceID]
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = s.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing')
		THROW 51002, 'Server certificate operation blocks service setting changes.', 1;

	UPDATE c SET [ConfigurationIdentity] = NEWID()
	FROM [dbo].[ServerCertificateConfigurationStates] c
	JOIN [dbo].[Services] s ON s.[ServerID] = c.[ServerID]
	JOIN (
		SELECT [ServiceID] FROM inserted
		UNION
		SELECT [ServiceID] FROM deleted
	) propertyRows ON propertyRows.[ServiceID] = s.[ServiceID];
END;
-- FUSECP:STATEMENT
CREATE TRIGGER [dbo].[TR_ServerCertificate_Providers]
ON [dbo].[Providers]
AFTER UPDATE, DELETE
AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (
		SELECT 1 FROM (
			SELECT [ProviderID] FROM inserted
			UNION
			SELECT [ProviderID] FROM deleted
		) changedProviders
		JOIN [dbo].[Services] s ON s.[ProviderID] = changedProviders.[ProviderID]
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = s.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing')
		THROW 51003, 'Server certificate operation blocks provider definition changes.', 1;

	UPDATE c SET [ConfigurationIdentity] = NEWID()
	FROM [dbo].[ServerCertificateConfigurationStates] c
	JOIN [dbo].[Services] s ON s.[ServerID] = c.[ServerID]
	JOIN (
		SELECT [ProviderID] FROM inserted
		UNION
		SELECT [ProviderID] FROM deleted
	) changedProviders ON changedProviders.[ProviderID] = s.[ProviderID];
END;
-- FUSECP:STATEMENT
CREATE TRIGGER [dbo].[TR_ServerCertificate_ServiceDefaults]
ON [dbo].[ServiceDefaultProperties]
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (
		SELECT 1 FROM (
			SELECT [ProviderID] FROM inserted
			UNION
			SELECT [ProviderID] FROM deleted
		) changedProviders
		JOIN [dbo].[Services] s ON s.[ProviderID] = changedProviders.[ProviderID]
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = s.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing')
		THROW 51004, 'Server certificate operation blocks provider setting changes.', 1;

	UPDATE c SET [ConfigurationIdentity] = NEWID()
	FROM [dbo].[ServerCertificateConfigurationStates] c
	JOIN [dbo].[Services] s ON s.[ServerID] = c.[ServerID]
	JOIN (
		SELECT [ProviderID] FROM inserted
		UNION
		SELECT [ProviderID] FROM deleted
	) changedProviders ON changedProviders.[ProviderID] = s.[ProviderID];
END;
-- FUSECP:STATEMENT
CREATE TRIGGER [dbo].[TR_ServerCertificate_ResourceGroups]
ON [dbo].[ResourceGroups]
AFTER UPDATE, DELETE
AS
BEGIN
	SET NOCOUNT ON;
	IF EXISTS (
		SELECT 1 FROM (
			SELECT [GroupID] FROM inserted
			UNION
			SELECT [GroupID] FROM deleted
		) changedGroups
		JOIN [dbo].[Providers] p ON p.[GroupID] = changedGroups.[GroupID]
		JOIN [dbo].[Services] s ON s.[ProviderID] = p.[ProviderID]
		JOIN [dbo].[ServerCertificateOperations] o ON o.[ServerID] = s.[ServerID]
		WHERE o.[Kind] <> N'Configuration:Writing')
		THROW 51005, 'Server certificate operation blocks provider group changes.', 1;

	UPDATE c SET [ConfigurationIdentity] = NEWID()
	FROM [dbo].[ServerCertificateConfigurationStates] c
	JOIN [dbo].[Services] s ON s.[ServerID] = c.[ServerID]
	JOIN [dbo].[Providers] p ON p.[ProviderID] = s.[ProviderID]
	JOIN (
		SELECT [GroupID] FROM inserted
		UNION
		SELECT [GroupID] FROM deleted
	) changedGroups ON changedGroups.[GroupID] = p.[GroupID];
END;
