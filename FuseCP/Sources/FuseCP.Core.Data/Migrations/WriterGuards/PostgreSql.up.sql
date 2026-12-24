-- FUSECP:STATEMENT
INSERT INTO public."ServerCertificateConfigurationStates" ("ServerID", "ConfigurationIdentity")
SELECT s."ServerID", (md5(random()::text || clock_timestamp()::text))::uuid
FROM public."Servers" s
ON CONFLICT ("ServerID") DO NOTHING;
-- FUSECP:STATEMENT
CREATE OR REPLACE FUNCTION public.fusecp_guard_server_certificate_server() RETURNS trigger AS $body$
DECLARE
	config_changed boolean;
	pin_changed boolean;
	target_id integer;
BEGIN
	IF TG_OP = 'INSERT' THEN
		INSERT INTO public."ServerCertificateConfigurationStates" ("ServerID", "ConfigurationIdentity")
		VALUES (NEW."ServerID", (md5(random()::text || clock_timestamp()::text))::uuid)
		ON CONFLICT ("ServerID") DO NOTHING;
		RETURN NEW;
	END IF;

	target_id := OLD."ServerID";
	IF TG_OP = 'DELETE' THEN
		IF EXISTS (SELECT 1 FROM public."ServerCertificateOperations" o
			WHERE o."ServerID" = target_id AND o."Kind" <> 'Configuration:Writing') THEN
			RAISE EXCEPTION 'Server certificate operation blocks Server deletion';
		END IF;
		DELETE FROM public."ServerCertificateConfigurationStates" WHERE "ServerID" = target_id;
		RETURN OLD;
	END IF;

	config_changed := (to_jsonb(NEW) - 'CertificateFingerprint') IS DISTINCT FROM
		(to_jsonb(OLD) - 'CertificateFingerprint');
	pin_changed := NEW."CertificateFingerprint" IS DISTINCT FROM OLD."CertificateFingerprint";
	IF EXISTS (SELECT 1 FROM public."ServerCertificateOperations" o
		WHERE o."ServerID" = target_id AND o."Kind" <> 'Configuration:Writing'
		AND (config_changed OR (pin_changed AND o."Kind" NOT LIKE '%:PinUpdate'
			AND o."Kind" NOT LIKE '%:Completing'))) THEN
		RAISE EXCEPTION 'Server certificate operation blocks Server configuration changes';
	END IF;

	IF config_changed THEN
		UPDATE public."ServerCertificateConfigurationStates"
		SET "ConfigurationIdentity" = (md5(random()::text || clock_timestamp()::text))::uuid
		WHERE "ServerID" = NEW."ServerID";
	END IF;
	RETURN NEW;
END;
$body$ LANGUAGE plpgsql;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Servers"
BEFORE INSERT OR UPDATE OR DELETE ON public."Servers"
FOR EACH ROW EXECUTE FUNCTION public.fusecp_guard_server_certificate_server();
-- FUSECP:STATEMENT
CREATE OR REPLACE FUNCTION public.fusecp_guard_server_certificate_service() RETURNS trigger AS $body$
DECLARE
	old_server integer;
	new_server integer;
BEGIN
	old_server := CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD."ServerID" END;
	new_server := CASE WHEN TG_OP = 'DELETE' THEN NULL ELSE NEW."ServerID" END;
	IF EXISTS (SELECT 1 FROM public."ServerCertificateOperations" o
		WHERE o."ServerID" IN (old_server, new_server) AND o."Kind" <> 'Configuration:Writing') THEN
		RAISE EXCEPTION 'Server certificate operation blocks service changes';
	END IF;
	UPDATE public."ServerCertificateConfigurationStates"
	SET "ConfigurationIdentity" = (md5(random()::text || clock_timestamp()::text))::uuid
	WHERE "ServerID" IN (old_server, new_server);
	IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
	RETURN NEW;
END;
$body$ LANGUAGE plpgsql;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Services"
BEFORE INSERT OR UPDATE OR DELETE ON public."Services"
FOR EACH ROW EXECUTE FUNCTION public.fusecp_guard_server_certificate_service();
-- FUSECP:STATEMENT
CREATE OR REPLACE FUNCTION public.fusecp_guard_server_certificate_service_property() RETURNS trigger AS $body$
DECLARE
	old_service integer;
	new_service integer;
BEGIN
	old_service := CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD."ServiceID" END;
	new_service := CASE WHEN TG_OP = 'DELETE' THEN NULL ELSE NEW."ServiceID" END;
	IF EXISTS (SELECT 1 FROM public."Services" s
		JOIN public."ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
		WHERE s."ServiceID" IN (old_service, new_service) AND o."Kind" <> 'Configuration:Writing') THEN
		RAISE EXCEPTION 'Server certificate operation blocks service setting changes';
	END IF;
	UPDATE public."ServerCertificateConfigurationStates" c
	SET "ConfigurationIdentity" = (md5(random()::text || clock_timestamp()::text))::uuid
	FROM public."Services" s
	WHERE s."ServerID" = c."ServerID" AND s."ServiceID" IN (old_service, new_service);
	IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
	RETURN NEW;
END;
$body$ LANGUAGE plpgsql;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceProperties"
BEFORE INSERT OR UPDATE OR DELETE ON public."ServiceProperties"
FOR EACH ROW EXECUTE FUNCTION public.fusecp_guard_server_certificate_service_property();
-- FUSECP:STATEMENT
CREATE OR REPLACE FUNCTION public.fusecp_guard_server_certificate_provider() RETURNS trigger AS $body$
DECLARE
	old_provider integer;
	new_provider integer;
BEGIN
	old_provider := CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD."ProviderID" END;
	new_provider := CASE WHEN TG_OP = 'DELETE' THEN NULL ELSE NEW."ProviderID" END;
	IF EXISTS (SELECT 1 FROM public."Services" s
		JOIN public."ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
		WHERE s."ProviderID" IN (old_provider, new_provider) AND o."Kind" <> 'Configuration:Writing') THEN
		RAISE EXCEPTION 'Server certificate operation blocks provider definition changes';
	END IF;
	UPDATE public."ServerCertificateConfigurationStates" c
	SET "ConfigurationIdentity" = (md5(random()::text || clock_timestamp()::text))::uuid
	FROM public."Services" s
	WHERE s."ServerID" = c."ServerID" AND s."ProviderID" IN (old_provider, new_provider);
	IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
	RETURN NEW;
END;
$body$ LANGUAGE plpgsql;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_Providers"
BEFORE UPDATE OR DELETE ON public."Providers"
FOR EACH ROW EXECUTE FUNCTION public.fusecp_guard_server_certificate_provider();
-- FUSECP:STATEMENT
CREATE OR REPLACE FUNCTION public.fusecp_guard_server_certificate_service_default() RETURNS trigger AS $body$
DECLARE
	old_provider integer;
	new_provider integer;
BEGIN
	old_provider := CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD."ProviderID" END;
	new_provider := CASE WHEN TG_OP = 'DELETE' THEN NULL ELSE NEW."ProviderID" END;
	IF EXISTS (SELECT 1 FROM public."Services" s
		JOIN public."ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
		WHERE s."ProviderID" IN (old_provider, new_provider) AND o."Kind" <> 'Configuration:Writing') THEN
		RAISE EXCEPTION 'Server certificate operation blocks provider setting changes';
	END IF;
	UPDATE public."ServerCertificateConfigurationStates" c
	SET "ConfigurationIdentity" = (md5(random()::text || clock_timestamp()::text))::uuid
	FROM public."Services" s
	WHERE s."ServerID" = c."ServerID" AND s."ProviderID" IN (old_provider, new_provider);
	IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
	RETURN NEW;
END;
$body$ LANGUAGE plpgsql;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ServiceDefaults"
BEFORE INSERT OR UPDATE OR DELETE ON public."ServiceDefaultProperties"
FOR EACH ROW EXECUTE FUNCTION public.fusecp_guard_server_certificate_service_default();
-- FUSECP:STATEMENT
CREATE OR REPLACE FUNCTION public.fusecp_guard_server_certificate_resource_group() RETURNS trigger AS $body$
DECLARE
	old_group integer;
	new_group integer;
BEGIN
	old_group := CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD."GroupID" END;
	new_group := CASE WHEN TG_OP = 'DELETE' THEN NULL ELSE NEW."GroupID" END;
	IF EXISTS (SELECT 1 FROM public."Providers" p
		JOIN public."Services" s ON s."ProviderID" = p."ProviderID"
		JOIN public."ServerCertificateOperations" o ON o."ServerID" = s."ServerID"
		WHERE p."GroupID" IN (old_group, new_group) AND o."Kind" <> 'Configuration:Writing') THEN
		RAISE EXCEPTION 'Server certificate operation blocks provider group changes';
	END IF;
	UPDATE public."ServerCertificateConfigurationStates" c
	SET "ConfigurationIdentity" = (md5(random()::text || clock_timestamp()::text))::uuid
	FROM public."Services" s
	JOIN public."Providers" p ON p."ProviderID" = s."ProviderID"
	WHERE s."ServerID" = c."ServerID" AND p."GroupID" IN (old_group, new_group);
	IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
	RETURN NEW;
END;
$body$ LANGUAGE plpgsql;
-- FUSECP:STATEMENT
CREATE TRIGGER "TR_ServerCertificate_ResourceGroups"
BEFORE UPDATE OR DELETE ON public."ResourceGroups"
FOR EACH ROW EXECUTE FUNCTION public.fusecp_guard_server_certificate_resource_group();
