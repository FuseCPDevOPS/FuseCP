// Copyright (C) 2025 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.IO;
using System.Xml;
using System.Security.Principal;
using System.Resources;
using System.Configuration;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Text;
using System.Web;
using System.Web.Compilation;
using System.Web.Configuration;
using System.Web.UI;
using System.Web.Security;
using System.Web.SessionState;
using System.Web.UI.WebControls;
using System.Net;
using MimeKit;
using MailKit;
using MailKit.Security;
using MailKit.Net.Smtp;
using System.Security.Cryptography;

using FuseCP.Core;
using FuseCP.Core.Client;
using FuseCP.WebPortal;
using System.Collections;
using System.Security.Authentication;
using System.Linq;

namespace FuseCP.Portal;


public class PortalUtils
{
	public const string SharedResourcesFile = "SharedResources.ascx.resx";
	public const string CONFIG_FOLDER = "~/App_Data/";
	public const string SUPPORTED_LOCALES_FILE = "SupportedLocales.config";
	public const string EXCHANGE_SERVER_HIERARCHY_FILE = "ESModule_ControlsHierarchy.config";
	public const string USER_ID_PARAM = "UserID";
	public const string SPACE_ID_PARAM = "SpaceID";
	public const string SEARCH_QUERY_PARAM = "Query";

	private static string CombineUnderRoot(string rootPath, string relativeSegment)
	{
		if (Path.IsPathRooted(relativeSegment))
			throw new InvalidOperationException("Path segment must be relative.");

		string normalizedSegment = relativeSegment
			.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
			.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
		string[] pathParts = normalizedSegment.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
		if (pathParts.Any(part => string.Equals(part, "..", StringComparison.Ordinal)))
			throw new InvalidOperationException("Path traversal segments are not allowed.");

		string rootFullPath = Path.GetFullPath(rootPath);
		string normalizedRoot = rootFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		string combinedPath = Path.GetFullPath(Path.Join(normalizedRoot, normalizedSegment));
		string rootPrefix = rootFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
		if (!combinedPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && !string.Equals(combinedPath, rootFullPath, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("Resolved path is outside of the expected root.");
		return combinedPath;
	}

	public static string CultureCookieName
	{
		get { return PortalConfiguration.SiteSettings["CultureCookieName"]; }
	}

	public static string ThemeCookieName
	{
		get { return PortalConfiguration.SiteSettings["ThemeCookieName"]; }
	}

	public static System.Globalization.CultureInfo CurrentCulture
	{
		get { return GetCurrentCulture(); }
	}

	public static System.Globalization.CultureInfo CurrentUICulture
	{
		get { return GetCurrentCulture(); }
	}

	public static string CurrentTheme
	{
		get { return GetCurrentTheme(); }
	}

	public static string CurrentThemeStyle
	{
		get { return GetCurrentThemeStyle(); }
	}

	internal static string GetCurrentTheme()
	{
		string theme = (string)HttpContext.Current.Items[ThemeCookieName];

		if (theme == null)
		{
			HttpCookie cookie = HttpContext.Current.Request.Cookies[ThemeCookieName];
			if (cookie != null)
			{
				theme = cookie.Value;

				if (!String.IsNullOrEmpty(theme))
				{
					HttpContext.Current.Items[ThemeCookieName] = theme;
					return theme;
				}
			}
		}
		return theme;
	}

	public static void SetCurrentTheme(string theme)
	{
		// theme
		if (!String.IsNullOrEmpty(theme))
		{

			HttpCookie cookieTheme = new HttpCookie(ThemeCookieName, theme);
			cookieTheme.HttpOnly = true;
			cookieTheme.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
			HttpContext.Current.Response.Cookies.Add(cookieTheme);
		}
	}

	internal static string GetCurrentThemeStyle()
	{
		string themeStyle = (string)HttpContext.Current.Items["UserThemeStyle"];

		if (themeStyle == null)
		{
			HttpCookie cookie = HttpContext.Current.Request.Cookies["UserThemeStyle"];
			if (cookie != null)
			{
				themeStyle = cookie.Value;

				if (!String.IsNullOrEmpty(themeStyle))
				{
					HttpContext.Current.Items["UserThemeStyle"] = themeStyle;
					return themeStyle;
				}
			}
		}
		return themeStyle;
	}

	internal static System.Globalization.CultureInfo GetCurrentCulture()
	{
		System.Globalization.CultureInfo ci = (System.Globalization.CultureInfo)
				HttpContext.Current.Items[CultureCookieName];

		if (ci == null)
		{
			HttpCookie localeCrumb = HttpContext.Current.Request.Cookies[CultureCookieName];
			if (localeCrumb != null)
			{
				ci = System.Globalization.CultureInfo.CreateSpecificCulture(localeCrumb.Value);

				if (ci != null)
				{
					HttpContext.Current.Items[CultureCookieName] = ci;
					return ci;
				}
			}
		}
		else
			return ci;

		return System.Threading.Thread.CurrentThread.CurrentCulture;
	}

	public static bool ParseBool(string val, bool defaultValue)
	{
		bool result = defaultValue;
		// Perf: allow only non-empty strings to go through
		if (!String.IsNullOrEmpty(val))
		{
			try
			{
				result = Boolean.Parse(val);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				/* do nothing */
			}
		}

		return result;
	}

	public static string AdminEmail
	{
		get { return PortalConfiguration.SiteSettings["AdminEmail"]; }
	}

	public static string FromEmail
	{
		get { return PortalConfiguration.SiteSettings["FromEmail"]; }
	}

	public static void SendMail(string from, string to, string bcc, string subject, string body, bool isBodyHtml = false)
	{
		using (var client = new SmtpClient())
		{
			// set SMTP client settings
			string smtpServer = PortalConfiguration.SiteSettings["SmtpHost"];
			int smtpPort = ParseIntWithDefault(PortalConfiguration.SiteSettings["SmtpPort"], 25);
			string smtpUsername = PortalConfiguration.SiteSettings["SmtpUsername"];
			string smtpPassword = PortalConfiguration.SiteSettings["SmtpPassword"];
			bool enableSsl = ParseBool(PortalConfiguration.SiteSettings["SmtpEnableSsl"],
				ParseBool(PortalConfiguration.SiteSettings["SmtpUseSsl"], false));
			bool enableLegacySSL = ParseBool(PortalConfiguration.SiteSettings["SmtpEnableLegacySSL"], false);

			// Determine SecureSocketOptions based on EnableSsl and Port
			// Common logic: Port 465 usually implies SslOnConnect, others often use StartTls. Adjust as needed.
			SecureSocketOptions secureSocketOptions = SecureSocketOptions.Auto;
			if (enableSsl)
			{
				secureSocketOptions = smtpPort == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
			}

			client.SslProtocols = enableLegacySSL ? SslProtocols.None : SslProtocols.Tls12 | SslProtocols.Tls13;








			client.Connect(smtpServer, smtpPort, secureSocketOptions);

			if (!String.IsNullOrEmpty(smtpUsername))
			{
				client.Authenticate(smtpUsername, smtpPassword);
			}

			// create message
			using var message = new MimeMessage();
			message.From.Add(MailboxAddress.Parse(from));
			message.To.Add(MailboxAddress.Parse(to));
			if (!String.IsNullOrEmpty(bcc))
				message.Bcc.Add(MailboxAddress.Parse(bcc));
			message.Subject = subject;
			message.Priority = MessagePriority.Urgent;

			// Create body
			var bodyBuilder = new BodyBuilder();
			if (isBodyHtml) bodyBuilder.HtmlBody = body;
			else bodyBuilder.TextBody = body;
			message.Body = bodyBuilder.ToMessageBody();

			// send message
			try
			{
				client.Send(message);
			}
			finally
			{
				client.Disconnect(true);
			}
		}
	}

	private static int ParseIntWithDefault(string value, int defaultValue)
	{
		if (Int32.TryParse(value, out int parsed) && parsed > 0)
			return parsed;

		return defaultValue;
	}

	public static void UserSignOut()
	{
		FormsAuthentication.SignOut();

		InvalidateSessionSafe();

		// Clear authentication cookie 
		HttpCookie rFormsCookie = new HttpCookie(FormsAuthentication.FormsCookieName, "");
		rFormsCookie.Expires = DateTime.Now.AddYears(-1);
		rFormsCookie.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
		HttpContext.Current.Response.Cookies.Add(rFormsCookie);

		// Clear session cookie  
		HttpCookie rSessionCookie = new HttpCookie("ASP.NET_SessionId", "");
		rSessionCookie.Expires = DateTime.Now.AddYears(-1);
		rSessionCookie.HttpOnly = true;
		rSessionCookie.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
		HttpContext.Current.Response.Cookies.Add(rSessionCookie);

		string logoutUrl = LoginRedirectUrl;
		if (IsLocalUrl(logoutUrl))
			HttpContext.Current.Response.Redirect(logoutUrl);
		else
			HttpContext.Current.Response.Redirect(DefaultPage.GetPageUrl(PortalConfiguration.SiteSettings["DefaultPage"]));
	}
	public static void UserSignOutOnly()
	{
		FormsAuthentication.SignOut();

		InvalidateSessionSafe();

		// Clear authentication cookie 
		HttpCookie rFormsCookie = new HttpCookie(FormsAuthentication.FormsCookieName, "");
		rFormsCookie.Expires = DateTime.Now.AddYears(-1);
		rFormsCookie.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
		HttpContext.Current.Response.Cookies.Add(rFormsCookie);

		// Clear session cookie  
		HttpCookie rSessionCookie = new HttpCookie("ASP.NET_SessionId", "");
		rSessionCookie.Expires = DateTime.Now.AddYears(-1);
		rSessionCookie.HttpOnly = true;
		rSessionCookie.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
		HttpContext.Current.Response.Cookies.Add(rSessionCookie);
	}

	public static void InvalidateAuthCookieSafe()
	{
		try
		{
			FormsAuthentication.SignOut();

			HttpCookie rFormsCookie = new HttpCookie(FormsAuthentication.FormsCookieName, "");
			rFormsCookie.Expires = DateTime.Now.AddYears(-1);
			rFormsCookie.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
			HttpContext.Current.Response.Cookies.Add(rFormsCookie);
		}
		catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
		{
			// Never let auth-cookie cleanup fail the request.
		}
	}

	private static void InvalidateSessionSafe()
	{
		var context = HttpContext.Current;
		if (context == null)
			return;

		if (context.Session != null)
		{
			context.Session.Clear();
			context.Session.Abandon();
		}

		// Remove session id from current response to prevent session fixation/reuse.
		var sessionManager = new SessionIDManager();
		sessionManager.RemoveSessionID(context);
	}

	public static MenuItem GetSpaceMenuItem(string menuItemKey)
	{
		MenuItem item = new MenuItem();
		item.Value = menuItemKey;

		menuItemKey = String.Concat("Space", menuItemKey);

		PortalPage page = PortalConfiguration.Site.Pages[menuItemKey];

		if (page != null)
			item.NavigateUrl = DefaultPage.GetPageUrl(menuItemKey);

		return item;
	}

	public static FormsAuthenticationTicket AuthTicket
	{
		get
		{
			FormsAuthenticationTicket authTicket = (FormsAuthenticationTicket)HttpContext.Current.Items[FormsAuthentication.FormsCookieName];

			if (authTicket == null)
			{
				// Prefer the server-validated FormsIdentity from the authentication pipeline.
				if (HttpContext.Current.User?.Identity is System.Web.Security.FormsIdentity formsId)
				{
					authTicket = formsId.Ticket;
					HttpContext.Current.Items[FormsAuthentication.FormsCookieName] = authTicket;
				}
				else
				{
					// Fallback: server-set response cookie for same-request scenarios (e.g. just after SetAuthTicket).
					HttpCookie authCookie = HttpContext.Current.Response.Cookies[FormsAuthentication.FormsCookieName];
					if (authCookie != null && !string.IsNullOrEmpty(authCookie.Value))
					{
						try
						{
							authTicket = FormsAuthentication.Decrypt(authCookie.Value);
							HttpContext.Current.Items[FormsAuthentication.FormsCookieName] = authTicket;
						}
						catch (CryptographicException)
						{
							// Stale/tampered cookie (e.g. machine key rotation): clear and continue as anonymous.
							UserSignOutOnly();
						}
						catch (ArgumentException)
						{
							// Malformed cookie payload should not break the request pipeline.
							InvalidateAuthCookieSafe();
						}
						catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
						{
							InvalidateAuthCookieSafe();
						}
					}
				}
			}

			return authTicket;
		}
	}

	private static void SetAuthTicket(FormsAuthenticationTicket ticket, bool persistent)
	{
		// issue authentication cookie
		HttpCookie authCookie = new HttpCookie(FormsAuthentication.FormsCookieName);
		authCookie.Domain = FormsAuthentication.CookieDomain;
		authCookie.Secure = FormsAuthentication.RequireSSL;
		authCookie.Path = FormsAuthentication.FormsCookiePath;
		authCookie.Value = FormsAuthentication.Encrypt(ticket);
		authCookie.HttpOnly = true;

		if (persistent)
			authCookie.Expires = ticket.Expiration;

		HttpContext.Current.Response.Cookies.Set(authCookie);
	}

	public static string ApplicationPath
	{
		get
		{
			return HttpContext.Current.Request.ApplicationPath == "/" ? "" : HttpContext.Current.Request.ApplicationPath;



		}
	}

	public static string GetSharedLocalizedString(string moduleName, string resourceKey)
	{
		string className = SharedResourcesFile.Replace(".resx", "");

		if (!String.IsNullOrEmpty(moduleName))
			className = String.Concat(moduleName, "_", className);

		return (string)HttpContext.GetGlobalResourceObject(className, resourceKey);
	}

	public static string GetLocalizedString(string virtualPath, string resourceKey)
	{
		return (string)HttpContext.GetLocalResourceObject(virtualPath, resourceKey);
	}

	public static string GetCurrentPageId()
	{
		return HttpContext.Current.Request.QueryString["pid"];
	}

	public static bool PageExists(string pageId)
	{
		return PortalConfiguration.Site.Pages[pageId] != null;
	}

	public static string GetLocalizedPageName(string pageId)
	{
		return DefaultPage.GetLocalizedPageName(pageId);
	}

	public static string SHA1(string plainText)
	{
		// Convert plain text into a byte array.
		byte[] plainTextBytes = Encoding.UTF8.GetBytes(plainText);

		using HashAlgorithm hash = System.Security.Cryptography.SHA1.Create();

		// Compute hash value of our plain text with appended salt.
		byte[] hashBytes = hash.ComputeHash(plainTextBytes);

		// Return the result.
		return Convert.ToBase64String(hashBytes);
	}

	public static bool ValidatePin(string username, string pin)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);
		return authService.ValidatePin(username, pin);
	}
	public static string SHA256(string plainText) => Providers.Cryptor.SHA256(plainText);

	public static int SendPin(string username)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);
		return authService.SendPin(username);
	}


	public static bool UpdateUserMfa(string username, bool activate)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);
		try
		{
			return usersService.UpdateUserMfa(username, activate);
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	public static string[] GetQrCodeData(string username)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);
		return usersService.GetUserMfaQrCodeData(username);
	}

	public static bool ActivateQrCode(string username, string pin)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);
		return usersService.ActivateUserMfaQrCode(username, pin);
	}

	public static bool ResetUserMfa(string username)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);
		return usersService.ResetUserMfaSecret(username);
	}

	// Re-authentication check: verifies the user's password without altering session
	// state. Returns true only when the credentials are valid. Used to gate sensitive
	// MFA operations (e.g. rotating the TOTP secret) behind proof of the password so a
	// stolen session cookie alone is not enough.
	public static bool VerifyUserPassword(string username, string password, string ipAddress)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);
		UserInfo user = authService.GetUserByUsernamePassword(username, SHA256(password), ipAddress);
		return user != null;
	}

	public static WebAuthnCredentialInfo[] GetMyWebAuthnCredentials()
	{
		return GetMyWebAuthnCredentials(null);
	}

	public static WebAuthnCredentialInfo[] GetMyWebAuthnCredentials(FormsAuthenticationTicket ticket)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, true, ticket);
		return authService.GetMyWebAuthnCredentials();
	}

	public static WebAuthnCredentialInfo[] GetWebAuthnCredentials(string username, string password, string ipAddress)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);
		return authService.GetWebAuthnCredentials(username, SHA256(password), ipAddress);
	}

	// Password-proven (login-flow) update of a stored WebAuthn credential. Used by
	// the sign-in ceremony: the ceremony ticket is a synthetic login ticket, and the
	// EnterpriseServer resolves its Basic-auth (SecurityContext) principal to the
	// supervisor account, so the ticket-based "My" endpoints cannot find or update the
	// user's credentials. The explicit username + SHA256(password) endpoint validates
	// the proven credentials directly and performs the sign-count update atomically.
	public static bool UpdateWebAuthnCredential(string username, string password, string ipAddress, WebAuthnCredentialInfo credential)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);
		return authService.UpdateWebAuthnCredential(username, SHA256(password), ipAddress, credential);
	}

	public static bool SaveMyWebAuthnCredential(WebAuthnCredentialInfo credential)
	{
		return SaveMyWebAuthnCredential(credential, null);
	}

	public static bool SaveMyWebAuthnCredential(WebAuthnCredentialInfo credential, FormsAuthenticationTicket ticket)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, true, ticket);
		return authService.SaveMyWebAuthnCredential(credential);
	}

	public static bool UpdateMyWebAuthnCredentialDisplayName(string credentialIdBase64, string displayName)
	{
		return UpdateMyWebAuthnCredentialDisplayName(credentialIdBase64, displayName, null);
	}

	public static bool UpdateMyWebAuthnCredentialDisplayName(string credentialIdBase64, string displayName, FormsAuthenticationTicket ticket)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, true, ticket);
		return authService.UpdateMyWebAuthnCredentialDisplayName(credentialIdBase64, displayName);
	}

	public static bool DeleteMyWebAuthnCredential(string credentialIdBase64)
	{
		return DeleteMyWebAuthnCredential(credentialIdBase64, null);
	}

	public static bool DeleteMyWebAuthnCredential(string credentialIdBase64, FormsAuthenticationTicket ticket)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, true, ticket);
		return authService.DeleteMyWebAuthnCredential(credentialIdBase64);
	}

	public static string CreateEncryptedAuthenticationTicket(string username, string password, string ipAddress, bool rememberLogin, string preferredLocale, string theme)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);

		UserInfo user = authService.GetUserByUsernamePassword(username, SHA256(password), ipAddress);
		FormsAuthenticationTicket ticket = CreateAuthTicket(user.Username, password, user.Role, rememberLogin);
		return FormsAuthentication.Encrypt(ticket);
	}

	public static int GetUserMfaMode(string username, string password, string ipAddress)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);
		UserInfo user = authService.GetUserByUsernamePassword(username, SHA256(password), ipAddress);

		return user.MfaMode;
	}

	public static void SetTicketAndCompleteLogin(string encryptedTicket, string username, bool rememberLogin, string preferredLocale, string theme)
	{
		var ticket = FormsAuthentication.Decrypt(encryptedTicket);
		SetAuthTicket(ticket, rememberLogin);
		CompleteUserLogin(username, rememberLogin, preferredLocale, theme);
	}

	public static int AuthenticateUser(string username, string password, string ipAddress)
	{
		esAuthentication authService = new esAuthentication();
		ConfigureEnterpriseServerProxy(authService, false);

		string passwordSH = SHA256(password);

		try
		{
			int authResult = authService.AuthenticateUser(username, passwordSH, ipAddress);

			if (authResult < 0)
			{
				return authResult;
			}

			UserInfo user = authService.GetUserByUsernamePassword(username, passwordSH, ipAddress);
			if (user == null)
			{
				return authResult;
			}

			if (!IsRoleAllowedToLogin(user.Role))
			{
				return BusinessErrorCodes.ERROR_USER_ACCOUNT_ROLE_NOT_ALLOWED;
			}

			if (authResult == BusinessSuccessCodes.SUCCESS_USER_MFA_ACTIVE)
			{
				return BusinessSuccessCodes.SUCCESS_USER_MFA_ACTIVE;
			}

			return authResult;

		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	private static bool IsRoleAllowedToLogin(UserRole role)
	{

		string tmp = GetExcludedRolesToLogin();

		if (tmp == null) tmp = string.Empty;

		string roleKey = (role).ToString();

		return !tmp.Contains(roleKey);
	}


	public static string GetExcludedRolesToLogin()
	{
		return PortalConfiguration.SiteSettings["ExcludedRolesToLogin"];
	}



	public static bool GetHideThemeAndLocale()
	{
		bool bResult = false;

		try
		{
			bResult = Convert.ToBoolean(PortalConfiguration.SiteSettings["HideThemeAndLocale"]);
		}
		catch (System.Exception swallowedEx) when (!(swallowedEx is System.OutOfMemoryException) && !(swallowedEx is System.StackOverflowException) && !(swallowedEx is System.AccessViolationException))
		{
		    System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + swallowedEx.Message);
		}

		return bResult;
	}

	public static bool GetHideDemoCheckbox()
	{
		bool bResult = false;

		try
		{
			bResult = Convert.ToBoolean(PortalConfiguration.SiteSettings["HideDemoCheckbox"]);
		}
		catch (System.Exception swallowedEx) when (!(swallowedEx is System.OutOfMemoryException) && !(swallowedEx is System.StackOverflowException) && !(swallowedEx is System.AccessViolationException))
		{
		    System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + swallowedEx.Message);
		}

		return bResult;
	}


	private static int GetAuthenticationFormsTimeout()
	{
		//default
		int retValue = 30;
		try
		{
			AuthenticationSection authenticationSection = WebConfigurationManager.GetSection("system.web/authentication") as AuthenticationSection;
			if (authenticationSection != null)
			{
				FormsAuthenticationConfiguration fac = authenticationSection.Forms;
				retValue = (int)Math.Truncate(fac.Timeout.TotalMinutes);
			}

		}
		catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
		{
			return retValue;
		}

		return retValue;
	}

	private static FormsAuthenticationTicket CreateAuthTicket(string username, string password,
		 UserRole role, bool persistent)
	{
		return new FormsAuthenticationTicket(
			 1,
			 username,
			 DateTime.Now,
			 persistent ? DateTime.Now.AddMonths(1) : DateTime.Now.AddMinutes(GetAuthenticationFormsTimeout()),
			 persistent,
			 String.Concat(password, Environment.NewLine, Enum.GetName(typeof(UserRole), role))
		);
	}

	public static int ChangeUserPassword(int userId, string newPassword)
	{
		// load user account
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);

		try
		{
			UserInfo user = usersService.GetUserById(userId);
			if (user == null)
				return BusinessErrorCodes.ERROR_USER_NOT_FOUND;

			// The target user id is explicit (set by the caller: self-service uses the
			// logged-in id, admin/peer uses the target id). It must not be overridden by the
			// authenticated ticket, otherwise an admin changing another user's password would
			// change their own password instead.
			// change FuseCP account password
			int result = usersService.ChangeUserPassword(userId, newPassword);
			if (result < 0)
				return result;

			// Verify the new password can be used by the authentication service before reporting success.
			esAuthentication authService = new esAuthentication();
			ConfigureEnterpriseServerProxy(authService, false);
			string ipAddress = HttpContext.Current?.Request?.UserHostAddress;
			string passwordHash = SHA256(newPassword);
			UserInfo verifiedUser = authService.GetUserByUsernamePassword(user.Username, passwordHash, ipAddress);
			if (verifiedUser == null)
				return BusinessErrorCodes.ERROR_USER_WRONG_PASSWORD;

			// change auth cookie
			if (String.Compare(user.Username, AuthTicket.Name, true) == 0)
			{
				FormsAuthenticationTicket ticket = CreateAuthTicket(user.Username, newPassword, user.Role, AuthTicket.IsPersistent);
				SetAuthTicket(ticket, AuthTicket.IsPersistent);
			}
			return result;
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	public static int UpdateUserAccount(UserInfo user)
	{
		return UpdateUserAccount(null, user);
	}

	public static int UpdateUserAccount(string taskId, UserInfo user)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);

		try
		{
			// update user in FuseCP
			return usersService.UpdateUserTask(taskId, user);
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	public static int AddUserAccount(List<string> log, UserInfo user, bool sendLetter, string password)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);

		try
		{
			// add user to FuseCP server
			// TODO correct value for prameter notes (instead of null).
			return usersService.AddUser(user, sendLetter, password, null);
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	public static int DeleteUserAccount(int userId)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);

		try
		{
			// add user to FuseCP server
			return usersService.DeleteUser(userId);
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	public static int ChangeUserStatus(int userId, UserStatus status)
	{
		esUsers usersService = new esUsers();
		ConfigureEnterpriseServerProxy(usersService, true);

		try
		{
			// add user to FuseCP server
			return usersService.ChangeUserStatus(userId, status);
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			throw;
		}
	}

	public static UserInfo GetCurrentUser()
	{
		UserInfo user = null;

		if (AuthTicket != null)
		{
			esUsers usersService = new esUsers();
			ConfigureEnterpriseServerProxy(usersService);

			user = usersService.GetUserByUsername(AuthTicket.Name);
		}

		return user;
	}

	private static void CompleteUserLogin(string username, bool rememberLogin,
		 string preferredLocale, string theme)
	{
		// store last successful username in the cookie
		HttpCookie cookie = new HttpCookie("FuseCPLogin", username);
		cookie.Secure = FormsAuthentication.RequireSSL;
		cookie.HttpOnly = true;
		HttpContext.Current.Response.Cookies.Add(cookie);

		// set language
		SetCurrentLanguage(preferredLocale);

		// set theme
		SetCurrentTheme(theme);

		//// remember me
		//if (rememberLogin)
		//    HttpContext.Current.Response.Cookies[FormsAuthentication.FormsCookieName].Expires = DateTime.Now.AddMonths(1);
	}

	public static void SetCurrentLanguage(string preferredLocale)
	{
		if (!String.IsNullOrEmpty(preferredLocale))
		{
			HttpCookie localeCrumb = new HttpCookie(CultureCookieName, preferredLocale);
			localeCrumb.HttpOnly = true;
			localeCrumb.Secure = System.Web.Security.FormsAuthentication.RequireSSL;
			HttpContext.Current.Response.Cookies.Add(localeCrumb);
		}
	}

	public static void ConfigureEnterpriseServerProxy(Web.Clients.ClientBase proxy)
	{
		ConfigureEnterpriseServerProxy(proxy, true);
	}

	public static void ConfigureEnterpriseServerProxy(Web.Clients.ClientBase proxy, bool applyPolicy, FormsAuthenticationTicket authTicket = null)
	{
		// load ES properties
		string serverUrl = PortalConfiguration.SiteSettings["EnterpriseServer"];

		EnterpriseServerProxyConfigurator cnfg = new EnterpriseServerProxyConfigurator();
		cnfg.EnterpriseServerUrl = serverUrl;

		// optional Core connection security settings (App_Data/SiteSettings.config);
		// CoreServer* keys are preferred, EnterpriseServer* keys kept as legacy fallbacks
		cnfg.RequireHttps = GetCoreServerRequireHttps();
		string fingerprintSettingKey;
		string certificateFingerprint = ResolveEnterpriseSecuritySetting(
			EnterpriseServerProxyConfigurator.RenamedCertificateFingerprintSettingKey,
			EnterpriseServerProxyConfigurator.LegacyCertificateFingerprintSettingKey,
			out fingerprintSettingKey);
		if (!String.IsNullOrEmpty(certificateFingerprint))
		{
			ValidateEnterpriseCertificateFingerprintSetting(fingerprintSettingKey, certificateFingerprint);
			cnfg.ServerCertificateFingerprint = certificateFingerprint;
		}
		string fingerprintsSettingKey;
		string certificateFingerprints = ResolveEnterpriseSecuritySetting(
			EnterpriseServerProxyConfigurator.RenamedCertificateFingerprintsSettingKey,
			EnterpriseServerProxyConfigurator.LegacyCertificateFingerprintsSettingKey,
			out fingerprintsSettingKey);
		if (!String.IsNullOrEmpty(certificateFingerprints))
		{
			string[] fingerprints = certificateFingerprints.Split(ENTERPRISE_FINGERPRINT_DELIMITERS, StringSplitOptions.RemoveEmptyEntries);
			foreach (string fingerprint in fingerprints)
				ValidateEnterpriseCertificateFingerprintSetting(fingerprintsSettingKey, fingerprint);
			cnfg.ServerCertificateFingerprints = fingerprints;
		}

		// create assertion
		if (applyPolicy)
		{
			if (authTicket == null) authTicket = AuthTicket;
			if (authTicket != null)
			{
				cnfg.Username = authTicket.Name;
				cnfg.Password = authTicket.UserData.Substring(0, authTicket.UserData.IndexOf(Environment.NewLine));
			}
		}

		cnfg.Configure(proxy);
	}

	public static bool GetCoreServerRequireHttps()
	{
		string requireHttpsSettingKey;
		string value = ResolveEnterpriseSecuritySetting(
			EnterpriseServerProxyConfigurator.RenamedRequireHttpsSettingKey,
			EnterpriseServerProxyConfigurator.LegacyRequireHttpsSettingKey,
			out requireHttpsSettingKey);
		return EnterpriseServerProxyConfigurator.ParseRequireHttpsSiteSetting(value, requireHttpsSettingKey);
	}

	private static readonly char[] ENTERPRISE_FINGERPRINT_DELIMITERS = new[] { ',', ';', ' ', '\t', '\r', '\n' };

	private static string ResolveEnterpriseSecuritySetting(string renamedKey, string legacyKey, out string effectiveSettingKey)
	{
		Func<string, string> getSetting = settingName => PortalConfiguration.SiteSettings[settingName];
		effectiveSettingKey = EnterpriseServerProxyConfigurator.ResolveRenamedSiteSettingKey(getSetting, renamedKey, legacyKey);
		return EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(getSetting, renamedKey, legacyKey);
	}

	private static void ValidateEnterpriseCertificateFingerprintSetting(string settingName, string value)
	{
		try
		{
			Web.Clients.ClientBase.NormalizeCertificateFingerprint(value);
		}
		catch (ArgumentException ex)
		{
			throw new InvalidOperationException(
				$"The '{settingName}' site setting in App_Data/SiteSettings.config is not a valid SHA-256 certificate fingerprint. {ex.Message}", ex);
		}
	}

	public static XmlNode GetModuleContentNode(WebPortalControlBase module)
	{
		XmlNodeList nodes = module.Module.SelectNodes("Content");
		return nodes.Count > 0 ? nodes[0] : null;
	}

	public static XmlNodeList GetModuleMenuItems(WebPortalControlBase module)
	{
		return module.Module.SelectNodes("MenuItem");
	}

	public static string FormatIconImageUrl(string url)
	{
		return url;
	}

	public static string FormatIconLinkUrl(object url)
	{
		return DefaultPage.GetPageUrl(url.ToString());
	}

	public static string GetThemedImage(string imageUrl)
	{
		Page page = HttpContext.Current.Handler as Page;
		return page != null ? page.ResolveUrl("~/App_Themes/" + page.Theme + "/Images/" + imageUrl) : VirtualPathUtility.ToAbsolute("~/App_Themes/Default/Images/" + imageUrl);

	}

	public static string GetThemedIcon(string iconUrl)
	{
		Page page = (Page)HttpContext.Current.Handler;
		return page.ResolveUrl("~/App_Themes/" + page.Theme + "/" + iconUrl);
	}

	public static void LoadStatesDropDownList(DropDownList list, string countryCode)
	{
		string xmlFilePath = PortalPathResolver.MapPath(CONFIG_FOLDER + "CountryStates.config");
		list.Items.Clear();
		if (File.Exists(xmlFilePath))
		{
			try
			{
				XmlDocument xmlDoc = new XmlDocument();
				xmlDoc.Load(xmlFilePath);

				List<ListItem> items = new List<ListItem>();

				XmlNodeList xmlNodes = xmlDoc.SelectNodes("//State[@countryCode=" + ToXPathLiteral(countryCode) + "]");
				foreach (XmlElement xmlNode in xmlNodes)
				{
					string nodeName = xmlNode.GetAttribute("name");
					string nodeKey = xmlNode.GetAttribute("key");

					items.Add(new ListItem(nodeName, nodeKey));
				}

				list.Items.AddRange(items.ToArray());
			}
			catch (System.Exception swallowedEx) when (!(swallowedEx is System.OutOfMemoryException) && !(swallowedEx is System.StackOverflowException) && !(swallowedEx is System.AccessViolationException))
			{
			    System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + swallowedEx.Message);
			}
		}
	}

	public static void LoadCountriesDropDownList(DropDownList list, string countryToSelect)
	{
		string countriesPath = PortalPathResolver.MapPath(CONFIG_FOLDER + "Countries.config");

		if (File.Exists(countriesPath))
		{
			try
			{
				XmlDocument xmlCountriesDoc = new XmlDocument();
				xmlCountriesDoc.Load(countriesPath);

				List<ListItem> items = new List<ListItem>();

				XmlNodeList xmlCountries = xmlCountriesDoc.SelectNodes("//Country");
				foreach (XmlElement xmlCountry in xmlCountries)
				{
					string countryName = xmlCountry.GetAttribute("name");
					string countryKey = xmlCountry.GetAttribute("key");

					if (String.Compare(countryKey, countryToSelect) == 0)
					{
						ListItem li = new ListItem(countryName, countryKey);
						li.Selected = true;
						items.Add(li);
					}
					else
						items.Add(new ListItem(countryName, countryKey));
				}

				list.Items.AddRange(items.ToArray());
			}
			catch (System.Exception swallowedEx) when (!(swallowedEx is System.OutOfMemoryException) && !(swallowedEx is System.StackOverflowException) && !(swallowedEx is System.AccessViolationException))
			{
			    System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + swallowedEx.Message);
			}
		}
	}


	public static void LoadCultureDropDownList(DropDownList list)
	{
		string localesPath = PortalPathResolver.MapPath(CONFIG_FOLDER + "SupportedLocales.config");

		if (File.Exists(localesPath))
		{

			string localeToSelect = CurrentCulture.Name;

			try
			{
				XmlDocument xmlLocalesDoc = new XmlDocument();
				xmlLocalesDoc.Load(localesPath);

				XmlNodeList xmlLocales = xmlLocalesDoc.SelectNodes("//Locale");
				for (int i = 0; i < xmlLocales.Count; i++)
				{
					XmlElement xmlLocale = (XmlElement)xmlLocales[i];

					string localeName = xmlLocale.GetAttribute("name");
					string localeKey = xmlLocale.GetAttribute("key");

					list.Items.Add(new ListItem(localeName, localeKey));
				}


				HttpCookie localeCrumb = HttpContext.Current?.Request.Cookies[CultureCookieName];
				if (localeCrumb != null)
				{
					ListItem item = list.Items.FindByValue(localeToSelect);
					if (item != null)
						item.Selected = true;
				}
				else
				{
					if (list.Items.Count > 0 && list.Items[0] != null)
					{
						SetCurrentLanguage(list.Items[0].Value);
						string rawUrl = HttpContext.Current.Request.RawUrl;
						if (IsLocalUrl(rawUrl))
							HttpContext.Current.Response.Redirect(rawUrl);
					}
				}
			}
#if NETCOREAPP
			catch (ResponseEndException)
			{
				throw;
			}
#endif
			catch (System.Exception swallowedEx) when (!(swallowedEx is System.OutOfMemoryException) && !(swallowedEx is System.StackOverflowException) && !(swallowedEx is System.AccessViolationException))
			{
			    System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + swallowedEx.Message);
			}
		}
	}

	#region Navigation Routines
	public static bool IsLocalUrl(string url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return false;
		}

		string normalizedUrl = url.Trim();
		if (normalizedUrl.StartsWith("//", StringComparison.Ordinal)
			|| normalizedUrl.StartsWith("\\\\", StringComparison.Ordinal)
			|| normalizedUrl.StartsWith("/\\", StringComparison.Ordinal)
			|| normalizedUrl.StartsWith("~/\\", StringComparison.Ordinal))
		{
			return false;
		}

		Uri absoluteUri;
		if (Uri.TryCreate(normalizedUrl, UriKind.Absolute, out absoluteUri))
		{
			Uri requestUrl = HttpContext.Current?.Request?.Url;
			return requestUrl != null
				&& String.Equals(requestUrl.Host, absoluteUri.Host, StringComparison.OrdinalIgnoreCase)
				&& String.Equals(requestUrl.Scheme, absoluteUri.Scheme, StringComparison.OrdinalIgnoreCase)
				&& requestUrl.Port == absoluteUri.Port;
		}

		if (normalizedUrl.StartsWith("~/", StringComparison.Ordinal))
		{
			return true;
		}

		return normalizedUrl.StartsWith("/", StringComparison.Ordinal)
			&& !normalizedUrl.StartsWith("//", StringComparison.Ordinal)
			&& !normalizedUrl.StartsWith("/\\", StringComparison.Ordinal)
			&& Uri.IsWellFormedUriString(normalizedUrl, UriKind.Relative);
	}

	public static string LoginRedirectUrl
	{
		get
		{
			string returnUrl = HttpContext.Current?.Request?.QueryString["ReturnUrl"];
			if (IsLocalUrl(returnUrl))
			{
				return returnUrl.StartsWith("~/", StringComparison.Ordinal)
					? VirtualPathUtility.ToAbsolute(returnUrl)
					: returnUrl;
			}

			return DefaultPage.GetPageUrl(PortalConfiguration.SiteSettings["DefaultPage"]);
		}
	}

	public static string GetUserHomePageUrl(int userId)
	{
		string userHomePageId = PortalConfiguration.SiteSettings["UserHomePage"];
		return userId > 0 ? NavigatePageURL(userHomePageId, USER_ID_PARAM, userId.ToString())
			 : NavigatePageURL(userHomePageId);
	}

	public static string GetUserCustomersPageId()
	{
		return PortalConfiguration.SiteSettings["UserCustomersPage"];
	}

	public static string GetUsersSearchPageId()
	{
		return PortalConfiguration.SiteSettings["UsersSearchPage"];
	}

	public static string GetSpacesSearchPageId()
	{
		return PortalConfiguration.SiteSettings["SpacesSearchPage"];
	}

	//TODO START
	public static string GetObjectSearchPageId()
	{
		return "SearchObject";
	}
	//TODO END

	public static string GetNestedSpacesPageId()
	{
		return PortalConfiguration.SiteSettings["NestedSpacesPage"];
	}

	public static string GetSpaceHomePageUrl(int spaceId)
	{
		string spaceHomePageId = PortalConfiguration.SiteSettings["SpaceHomePage"];
		return spaceId > -1 ? NavigatePageURL(spaceHomePageId, SPACE_ID_PARAM, spaceId.ToString())
			 : NavigatePageURL(spaceHomePageId);
	}

	public static string GetLoggedUserAccountPageUrl()
	{
		return NavigatePageURL(PortalConfiguration.SiteSettings["LoggedUserAccountPage"]);
	}

	public static string NavigateURL()
	{
		return NavigateURL(null, null);
	}

	public static string NavigatePageURL(string pageId)
	{
		return NavigatePageURL(pageId, null, null, new string[] { });
	}

	public static string NavigateURL(string keyName, string keyValue, params string[] additionalParams)
	{
		return NavigatePageURL(HttpContext.Current.Request.QueryString[DefaultPage.PAGE_ID_PARAM], keyName, keyValue, additionalParams);
	}

	public static string NavigatePageURL(string pageId, string keyName, string keyValue, params string[] additionalParams)
	{
		string navigateUrl = DefaultPage.DEFAULT_PAGE;

		List<string> urlBuilder = new List<string>();

		// add page id parameter
		if (!String.IsNullOrEmpty(pageId))
			urlBuilder.Add(String.Concat(DefaultPage.PAGE_ID_PARAM, "=", pageId));

		// add specified key
		if (!String.IsNullOrEmpty(keyName) && !String.IsNullOrEmpty(keyValue))
			urlBuilder.Add(String.Concat(keyName, "=", keyValue));

		// load additional params
		if (additionalParams != null)
		{
			string controlId = null;
			string moduleDefinitionId = null;
			//
			foreach (string paramStr in additionalParams)
			{
				if (paramStr.StartsWith("ctl=", StringComparison.InvariantCultureIgnoreCase))
				{
					// ensure page exists and avoid unnecessary exceptions throw
					if (PortalConfiguration.Site.Pages.ContainsKey(pageId))
					{
						string[] pair = paramStr.Split('=');
						controlId = pair[1];
					}

				}
				else if (paramStr.StartsWith("moduleDefId=", StringComparison.InvariantCultureIgnoreCase))
				{
					// ensure page exists and avoid unnecessary exceptions throw
					if (PortalConfiguration.Site.Pages.ContainsKey(pageId))
					{
						string[] pair = paramStr.Split('=');
						moduleDefinitionId = pair[1];
					}
					continue;
				}
				urlBuilder.Add(paramStr);
			}
			if (!String.IsNullOrEmpty(moduleDefinitionId) && !String.IsNullOrEmpty(controlId))
			{
				int? pmKey = PortalConfiguration.ModuleDefinitions.Values
					.Where(md => String.Equals(md.Id, moduleDefinitionId, StringComparison.InvariantCultureIgnoreCase)
						&& md.Controls.Values.Any(mc => mc.Key.Equals(controlId, StringComparison.InvariantCultureIgnoreCase)))
					.SelectMany(md => PortalConfiguration.Site.Modules.Keys.Where(moduleKey =>
						String.Equals(PortalConfiguration.Site.Modules[moduleKey].ModuleDefinitionID, md.Id,
							StringComparison.InvariantCultureIgnoreCase)))
					.Select(moduleKey => (int?)moduleKey)
					.FirstOrDefault();

				if (pmKey.HasValue)
				{
					// 5. Append module id parameter
					urlBuilder.Add("mid=" + pmKey.Value);
					goto End;
				}
			}
		}

	End:
		if (urlBuilder.Count > 0)
			navigateUrl += String.Concat("?", String.Join("&", urlBuilder.ToArray()));

		return navigateUrl;
	}

	public static string EditUrl(string keyName, string keyValue, string controlKey, params string[] additionalParams)
	{
		List<string> url = new List<string>();

		string pageId = HttpContext.Current.Request.QueryString[DefaultPage.PAGE_ID_PARAM];

		if (!String.IsNullOrEmpty(pageId))
			url.Add(String.Concat(DefaultPage.PAGE_ID_PARAM, "=", pageId));

		if (!String.IsNullOrEmpty(HttpContext.Current.Request.QueryString["mid"]))
			url.Add(String.Concat(DefaultPage.MODULE_ID_PARAM, "=", HttpContext.Current.Request.QueryString["mid"]));

		url.Add(String.Concat(DefaultPage.CONTROL_ID_PARAM, "=", controlKey));

		if (!String.IsNullOrEmpty(keyName) && !String.IsNullOrEmpty(keyValue))
		{
			url.Add(String.Concat(keyName, "=", keyValue));
		}

		if (additionalParams != null)
		{
			foreach (string additionalParam in additionalParams)
			{
				if (!String.IsNullOrEmpty(HttpContext.Current.Request.QueryString["mid"]))
				{
					if (!additionalParam.Contains("mid="))
					{
						url.Add(additionalParam);
					}
				}
				else
					url.Add(additionalParam);
			}
		}

		return "~/Default.aspx?" + String.Join("&", url);
	}
	#endregion

	public static string GetGeneralESControlKey(string controlKey)
	{
		string generalControlKey = string.Empty;

		string appData = PortalPathResolver.MapPath(CONFIG_FOLDER);
		string xmlFilePath = CombineUnderRoot(appData, EXCHANGE_SERVER_HIERARCHY_FILE);
		if (File.Exists(xmlFilePath))
		{
			try
			{
				XmlDocument xmlDoc = new XmlDocument();
				xmlDoc.Load(xmlFilePath);

				// Restrict controlKey to safe identifier characters.
				if (!string.IsNullOrEmpty(controlKey) && !System.Text.RegularExpressions.Regex.IsMatch(controlKey, @"^[A-Za-z0-9._\-]+$"))
					return generalControlKey;

				XmlNodeList nodes = xmlDoc.SelectNodes("/Controls/Control");
				if (nodes != null)
				{
					foreach (XmlNode node in nodes)
					{
						if (node is XmlElement element && String.Equals(element.GetAttribute("key"), controlKey, StringComparison.Ordinal))
						{
							generalControlKey = element.HasAttribute("general_key") ? element.GetAttribute("general_key") : element.GetAttribute("key");
							break;
						}
					}
				}
			}
			catch (System.Exception swallowedEx) when (!(swallowedEx is System.OutOfMemoryException) && !(swallowedEx is System.StackOverflowException) && !(swallowedEx is System.AccessViolationException))
			{
			    System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + swallowedEx.Message);
			}
		}
		return generalControlKey;
	}

	private static string ToXPathLiteral(string value)
	{
		if (value == null)
			return "''";

		if (!value.Contains("'"))
			return "'" + value + "'";

		if (!value.Contains("\""))
			return "\"" + value + "\"";

		string[] parts = value.Split('\'');
		StringBuilder builder = new StringBuilder("concat(");
		for (int i = 0; i < parts.Length; i++)
		{
			if (i > 0)
				builder.Append(", \"'\", ");

			builder.Append("'");
			builder.Append(parts[i]);
			builder.Append("'");
		}
		builder.Append(")");

		return builder.ToString();
	}
}


/*
 // 
 */
