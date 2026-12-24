-- FUSECP:STATEMENT
DROP TRIGGER "TR_ServerCertificate_ResourceGroups" ON public."ResourceGroups";
-- FUSECP:STATEMENT
DROP FUNCTION public.fusecp_guard_server_certificate_resource_group();
-- FUSECP:STATEMENT
DROP TRIGGER "TR_ServerCertificate_ServiceDefaults" ON public."ServiceDefaultProperties";
-- FUSECP:STATEMENT
DROP FUNCTION public.fusecp_guard_server_certificate_service_default();
-- FUSECP:STATEMENT
DROP TRIGGER "TR_ServerCertificate_Providers" ON public."Providers";
-- FUSECP:STATEMENT
DROP FUNCTION public.fusecp_guard_server_certificate_provider();
-- FUSECP:STATEMENT
DROP TRIGGER "TR_ServerCertificate_ServiceProperties" ON public."ServiceProperties";
-- FUSECP:STATEMENT
DROP FUNCTION public.fusecp_guard_server_certificate_service_property();
-- FUSECP:STATEMENT
DROP TRIGGER "TR_ServerCertificate_Services" ON public."Services";
-- FUSECP:STATEMENT
DROP FUNCTION public.fusecp_guard_server_certificate_service();
-- FUSECP:STATEMENT
DROP TRIGGER "TR_ServerCertificate_Servers" ON public."Servers";
-- FUSECP:STATEMENT
DROP FUNCTION public.fusecp_guard_server_certificate_server();
