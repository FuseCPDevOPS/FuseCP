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

using System.ServiceModel;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using FuseCP.Web.Services;
using FuseCP.Providers;
using FuseCP.Agent.Utils;

namespace FuseCP.Agent
{
	public class PasswordValidator
	{
		static readonly ConcurrentDictionary<string, DateTimeOffset> NonceCache = new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);

		public static bool Validate(string password)
		{
			if (!Settings.AllowLegacyPasswordAuthentication)
			{
				Log.WriteWarning("Server authentication rejected a legacy password attempt because legacy password authentication is disabled. Stored secret: {0}", DescribeStoredSecret());
				return false;
			}

			if (password == Settings.Password)
				return true;

			Log.WriteWarning("Server authentication rejected a legacy password attempt: the presented credential does not match the stored server secret. Stored secret: {0}", DescribeStoredSecret());
			return false;
		}

		public static bool ValidateRequestAuthentication(ServerRequestAuthenticationData requestAuthentication)
		{
			if (requestAuthentication == null)
			{
				Log.WriteWarning("Server request authentication was rejected because no authentication data was supplied.");
				return false;
			}

			if (!string.Equals(requestAuthentication.Version, ServerRequestAuthentication.CurrentVersion, StringComparison.Ordinal))
			{
				Log.WriteWarning("Server request authentication was rejected: protocol version mismatch (received '{0}', expected '{1}'). The connecting Enterprise/Core build may be older than this Agent.",
					requestAuthentication.Version, ServerRequestAuthentication.CurrentVersion);
				return false;
			}

			if (string.IsNullOrEmpty(requestAuthentication.Timestamp) ||
				string.IsNullOrEmpty(requestAuthentication.Nonce) ||
				string.IsNullOrEmpty(requestAuthentication.Signature))
			{
				Log.WriteWarning("Server request authentication was rejected: missing required fields (timestamp={0}, nonce={1}, signature={2}).",
					!string.IsNullOrEmpty(requestAuthentication.Timestamp),
					!string.IsNullOrEmpty(requestAuthentication.Nonce),
					!string.IsNullOrEmpty(requestAuthentication.Signature));
				return false;
			}

			if (!long.TryParse(requestAuthentication.Timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixTimestamp))
			{
				Log.WriteWarning("Server request authentication was rejected: the timestamp '{0}' is not a valid integer.", requestAuthentication.Timestamp);
				return false;
			}

			DateTimeOffset timestamp;
			try
			{
				timestamp = DateTimeOffset.FromUnixTimeSeconds(unixTimestamp);
			}
			catch (ArgumentOutOfRangeException)
			{
				Log.WriteWarning("Server request authentication was rejected: the timestamp '{0}' is out of range.", requestAuthentication.Timestamp);
				return false;
			}

			var now = DateTimeOffset.UtcNow;
			if ((now - timestamp).Duration() > TimeSpan.FromSeconds(ServerRequestAuthentication.DefaultAllowedClockSkewSeconds))
			{
				Log.WriteWarning("Server request authentication was rejected: clock skew of {0:F0}s exceeds the allowed {1}s window. Check time synchronization on both machines.",
					(now - timestamp).TotalSeconds, ServerRequestAuthentication.DefaultAllowedClockSkewSeconds);
				return false;
			}

			PruneExpiredNonces(now);
			if (!NonceCache.TryAdd(requestAuthentication.Nonce, now))
			{
				Log.WriteWarning("Server request authentication was rejected: replayed nonce within the skew window.");
				return false;
			}

			var expectedSignature = ServerRequestAuthentication.ComputeSignature(
				Settings.Password,
				requestAuthentication.Action,
				requestAuthentication.Resource,
				requestAuthentication.Timestamp,
				requestAuthentication.Nonce,
				requestAuthentication.KeyId,
				requestAuthentication.ClusterId);

			if (!ServerRequestAuthentication.FixedTimeEquals(expectedSignature, requestAuthentication.Signature))
			{
				NonceCache.TryRemove(requestAuthentication.Nonce, out _);
				Log.WriteWarning("Server request authentication was rejected: signature mismatch for action '{0}' resource '{1}' keyId '{2}'. Stored secret: {3}. A mismatch usually means the password used by Enterprise differs from the one configured on this Agent, or the hardened overlay (appsettings.hardened.json) overrides appsettings.json.",
					requestAuthentication.Action, requestAuthentication.Resource, requestAuthentication.KeyId, DescribeStoredSecret());
				return false;
			}

			return true;
		}

		static string DescribeStoredSecret()
		{
			var secret = Settings.Password;
			if (string.IsNullOrEmpty(secret)) return "<empty>";
			if (secret.StartsWith("SHA256:", StringComparison.Ordinal))
				return $"SHA256 format, length {secret.Length}, digest prefix '{secret.Substring(7, Math.Min(8, secret.Length - 7))}'";
			return $"non-SHA256 format, length {secret.Length}";
		}

		static void PruneExpiredNonces(DateTimeOffset now)
		{
			var expiryThreshold = now - TimeSpan.FromSeconds(ServerRequestAuthentication.DefaultAllowedClockSkewSeconds);
			foreach (var nonce in NonceCache.Where(n => n.Value < expiryThreshold).ToList())
				NonceCache.TryRemove(nonce.Key, out _);
		}

		public static void Init()
		{
			FuseCP.Web.Services.UserNamePasswordValidator.ValidateServer = Validate;
			FuseCP.Web.Services.UserNamePasswordValidator.ValidateServerRequestAuthentication = ValidateRequestAuthentication;
		}

	}
}
