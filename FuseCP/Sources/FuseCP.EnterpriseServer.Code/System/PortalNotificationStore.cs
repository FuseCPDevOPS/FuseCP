// Copyright (C) 2026 FuseCP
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
using System.Linq;
using FuseCP.EnterpriseServer.Data.Entities;
using Microsoft.EntityFrameworkCore;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;

namespace FuseCP.EnterpriseServer
{
	public enum PortalNotificationAudience
	{
		Everyone = 0,
		Role = 1,
		User = 2
	}

	public static class PortalNotificationStore
	{
		public static void Set(DataContext database, string id, PortalNotificationAudience audience,
			int? audienceId, string messageKey, string messageArgument, string fallbackMessage, int severity)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(id);
			ArgumentException.ThrowIfNullOrWhiteSpace(messageKey);
			ArgumentException.ThrowIfNullOrWhiteSpace(fallbackMessage);
			if (id.Length > 100 || messageKey.Length > 100 || messageArgument?.Length > 255 ||
				fallbackMessage.Length > 1000)
				throw new ArgumentException("The portal notification exceeds its supported length.");
			if (!Enum.IsDefined(audience) ||
				(audience == PortalNotificationAudience.Everyone ? audienceId != null : audienceId == null || audienceId <= 0))
				throw new ArgumentException("The portal notification audience is invalid.");
			if (severity < 0 || severity > 2)
				throw new ArgumentOutOfRangeException(nameof(severity));

			using var transaction = database.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
			var notification = database.Set<PortalNotification>().SingleOrDefault(item => item.Id == id);
			if (notification == null)
			{
				notification = new PortalNotification { Id = id };
				database.Set<PortalNotification>().Add(notification);
			}
			notification.AudienceType = (int)audience;
			notification.AudienceId = audienceId;
			notification.MessageKey = messageKey;
			notification.MessageArgument = messageArgument;
			notification.FallbackMessage = fallbackMessage;
			notification.Severity = severity;
			database.SaveChanges();
			transaction.Commit();
		}

		public static void Clear(DataContext database, string id)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(id);
			database.Set<PortalNotification>().Where(item => item.Id == id).ExecuteDelete();
		}

		internal static PortalNotificationInfo[] GetVisible(DataContext database, int userId, int roleId)
		{
			if (userId <= 0 || roleId <= 0)
				throw new ArgumentOutOfRangeException(nameof(userId));

			return database.Set<PortalNotification>().AsNoTracking()
				.Where(item =>
					(item.AudienceType == (int)PortalNotificationAudience.Everyone && item.AudienceId == null) ||
					(item.AudienceType == (int)PortalNotificationAudience.Role && item.AudienceId == roleId) ||
					(item.AudienceType == (int)PortalNotificationAudience.User && item.AudienceId == userId))
				.OrderByDescending(item => item.Severity).ThenBy(item => item.Id)
				.Select(item => new PortalNotificationInfo
				{
					Id = item.Id,
					MessageKey = item.MessageKey,
					MessageArgument = item.MessageArgument,
					FallbackMessage = item.FallbackMessage,
					Severity = item.Severity
				}).ToArray();
		}
	}
}
