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

#if NETCOREAPP

using System.Reflection;
using System;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using FuseCP.Web.Services;
using FuseCP.Web.Clients;
using FuseCP.Portal.WebAuthn;
public class Program
{

	public static void Main(string[] args)
	{
		Configuration.IsPortal = true;
		Assembly embeddedEnterprise = null;
		Server.ConfigurationComplete = () =>
		{
			AssemblyLoader.Init(Configuration.ProbingPaths, Configuration.ExposeWebServices, true);
			embeddedEnterprise = TryLoadEnterpriseServerAssembly();
			if (embeddedEnterprise != null)
				Configuration.SchedulerEnabled = true;
		};
		Server.ConfigureApp = app =>
		{
			WebAuthnServices.SetProvider(app.Services);
			app.UseWebForms(options =>
			{
				options.AddHandleExtensions(".less");
				if (OperatingSystem.IsLinux())
					options.PhysicalPath(AppContext.BaseDirectory);
			});
		};
		Server.ConfigureBuilder = builder =>
		{
			WebAuthnServices.Register(builder.Services);

			if (embeddedEnterprise != null)
			{
				var initializer = embeddedEnterprise.GetType("FuseCP.EnterpriseServer.Code.Initializer");
				var init = initializer.GetMethod("Init");
				init?.Invoke(null, new[] { builder.Services });
			}
		};
		StartupCore.Init(args);
		
		/*var builder = WebApplication.CreateBuilder(args);

		// Add services to the container.
		//builder.Services.AddRazorPages();
		//builder.Services.AddControllersWithViews();

		var app = builder.Build();

		app.UseStaticFiles();

		//app.UseAuthorization();

		app.UseWebForms();

		//app.MapDefaultControllerRoute();

		app.Run();*/

	}

	private static Assembly TryLoadEnterpriseServerAssembly()
	{
		try
		{
			return Assembly.Load("FuseCP.EnterpriseServer");
		}
		catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
		{
			// Fall back to explicit probe paths for split Portal/EnterpriseServer layouts.
			System.Diagnostics.Trace.TraceWarning("Could not load 'FuseCP.EnterpriseServer' assembly directly. Reason: {0}", ex.Message);
		}

		var probePaths = (Configuration.ProbingPaths ?? string.Empty)
			.Split(new[] { ';', ',' }, System.StringSplitOptions.RemoveEmptyEntries)
			.Select(p => p.Trim())
			.Where(p => p.Length > 0);

		foreach (var probePath in probePaths)
		{
			try
			{
				var basePath = Path.IsPathRooted(probePath)
					? probePath
					: Path.GetFullPath(Path.Join(AppContext.BaseDirectory, probePath));
				var candidate = Path.Join(basePath, "FuseCP.EnterpriseServer.dll");
				if (!File.Exists(candidate)) continue;

				return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				// Try next configured path.
				System.Diagnostics.Trace.TraceWarning("Could not probe path '{0}' for 'FuseCP.EnterpriseServer.dll'. Reason: {1}", probePath, ex.Message);
			}
		}

		return null;
	}
}
#endif
