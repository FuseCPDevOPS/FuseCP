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
using System.Reflection;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.ExceptionServices;
using FuseCP.Providers;

namespace FuseCP.Web.Clients
{
	public class ClientAssemblyBase
	{
		public string AssemblyName { get; set; }
		public ClientBase Client { get; set; }

		// Transitional alias: persisted configuration (SiteSettings.config,
		// installer-written defaults) may still reference the pre-rename host
		// assemblies. Map legacy names onto the renamed hosts, falling back to the
		// legacy assembly when the renamed one is not present. Remove the aliases
		// after one release cycle.
		static readonly System.Collections.Generic.Dictionary<string, string> LegacyAssemblyAliases =
			new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal)
			{
				{ "FuseCP.EnterpriseServer", "FuseCP.Core" },
				{ "FuseCP.Server", "FuseCP.Agent" },
			};

		Assembly Assembly => LoadHostAssembly(AssemblyName);

		static Assembly LoadHostAssembly(string assemblyName)
		{
			if (assemblyName != null && LegacyAssemblyAliases.TryGetValue(assemblyName, out var mappedName))
			{
				try
				{
					return Assembly.Load(mappedName);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					System.Diagnostics.Trace.TraceWarning("Exception swallowed: " + ex.Message);
				}
			}
			return Assembly.Load(assemblyName);
		}

		 Assembly serviceAssembly = null;
		static readonly object Lock = new object();

		void GetMethod(string typeName, string methodName, out Assembly assembly, out Type type, out MethodInfo method)
		{
			assembly = Assembly;
			type = assembly.GetType(typeName);
			method = type.GetMethod(methodName);
			if (method == null) throw new ArgumentException($"Method {methodName} not found");
		}

		protected T Invoke<T>(string typeName, string methodName, object[] parameters)
		{
			Assembly assembly;
			Type type;
			MethodInfo method;
			GetMethod(typeName, methodName, out assembly, out type, out method);
			return Invoke<T>(assembly, type, method, methodName, parameters);
		}

		protected T Invoke<T>(Assembly assembly, Type type, MethodInfo method, string methodName, object[] parameters)
		{
			var principal = Thread.CurrentPrincipal;

			// authentication
			if (Client.IsAuthenticated)
			{
				if (Client.Credentials == null) throw new UnauthorizedAccessException("You must specify user credentials to access this service.");

				lock (Lock)
				{
					if (serviceAssembly == null) serviceAssembly = Assembly.Load("FuseCP.Web.Services");
				}
				var validatorType = serviceAssembly.GetType("FuseCP.Web.Services.UserNamePasswordValidator");
				var validatorPolicyField = validatorType.GetField("Policy");
				var validator = Activator.CreateInstance(validatorType);
				var policyType = serviceAssembly.GetType("FuseCP.Web.Services.PolicyAttribute");
				var policy = Activator.CreateInstance(policyType, Client.Policy.Policy);
				validatorPolicyField.SetValue(validator, policy);

#if NETFRAMEWORK
				var validateMethod = validatorType.GetMethod("Validate", BindingFlags.Public | BindingFlags.Instance);
#else
				MethodInfo validateMethod = null;
#endif
				if (validateMethod != null) validateMethod.Invoke(validator, new object[] { Client.Credentials.UserName, Client.Credentials.Password });
				else
				{
					validateMethod = validatorType.GetMethod("ValidateAsync", BindingFlags.Public | BindingFlags.Instance);
					if (validateMethod != null)
					{
						var valueTask = (ValueTask)validateMethod.Invoke(validator, new object[] { Client.Credentials.UserName, Client.Credentials.Password });
						if (!valueTask.IsCompleted || valueTask.IsFaulted) valueTask.AsTask().Wait();
					}
					else throw new NotSupportedException("Validator method not found.");
				}
			}
			object service = Activator.CreateInstance(type);
			using IDisposable disposableService = service as IDisposable;

			try
			{
				// set soap headers
				if (Client.HasSoapHeaders)
				{
					var serviceInterface = Client.ServiceInterface;
					var serviceMethod = serviceInterface.GetMethod(methodName);
					var attr = serviceMethod.GetCustomAttribute<SoapHeaderAttribute>();
					if (attr != null)
					{
						var soapHeader = Client.SoapHeader;
						if (soapHeader == null) throw new Exception($"The call to {type.Name}.{methodName} requires a SoapHeader.");

						soapHeader = DataContractCopier.Clone(soapHeader);

						var prop = type.GetProperty(attr.Field);
						if (prop == null)
						{
							var field = type.GetField(attr.Field);
							field.SetValue(service, soapHeader);
						}
						else
						{
							prop.SetValue(service, soapHeader);
						}
					}
				}

				parameters = (object[])DataContractCopier.Clone(parameters);

				object result;
				try
				{
					result = method.Invoke(service, parameters);
				}
				catch (TargetInvocationException ex) when (ex.InnerException != null)
				{
					ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
					throw;
				}

				return (T)DataContractCopier.Clone(result);
			}
			finally
			{
				Thread.CurrentPrincipal = principal;
			}
		}
		protected void Invoke(string typeName, string methodName, object[] parameters)
		{
			Invoke<object>(typeName, methodName, parameters);
		}


		protected T Invoke<T, TItem>(string typeName, string methodName, object[] parameters)
		{
			var result = Invoke<object>(typeName, methodName, parameters);
			if (result is IEnumerable<TItem> list)
			{
				object listArray = list.ToArray();
				return (T)listArray;
			}
			throw new NotSupportedException();
		}

		TaskScheduler Scheduler => SynchronizationContext.Current == null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext();
		protected Task<T> InvokeAsync<T>(string typeName, string methodName, object[] parameters)
		{
			return Task.Factory.StartNew<T>(() => Invoke<T>(typeName, methodName, parameters),
				CancellationToken.None,
				TaskCreationOptions.None,
				Scheduler);
		}
		protected Task<T> InvokeAsync<T, TItem>(string typeName, string methodName, object[] parameters)
		{
			var scheduler = SynchronizationContext.Current == null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext();
			return Task.Factory.StartNew<T>(() => Invoke<T, TItem>(typeName, methodName, parameters),
				CancellationToken.None,
				TaskCreationOptions.None,
				scheduler);
		}
		protected Task InvokeAsync(string typeName, string methodName, object[] parameters)
		{
			return Task.Factory.StartNew(() => Invoke<object>(typeName, methodName, parameters),
				CancellationToken.None,
				TaskCreationOptions.None,
				Scheduler);
		}
	}
}
