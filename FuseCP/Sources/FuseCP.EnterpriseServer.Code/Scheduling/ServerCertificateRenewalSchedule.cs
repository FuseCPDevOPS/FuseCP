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
using System.Data;
using System.Linq;
using FuseCP.EnterpriseServer.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FuseCP.EnterpriseServer
{
	internal static class ServerCertificateRenewalSchedule
	{
		internal const string TaskId = "SCHEDULE_TASK_RENEW_SERVER_CERTIFICATES";
		private const string TaskType = "FuseCP.EnterpriseServer.RenewServerCertificatesTask, FuseCP.EnterpriseServer.Code";

		internal static void NormalizeSchedulerTimes(ScheduleInfo schedule)
		{
			// Scheduler dates are local wall-clock values; PostgreSQL requires UTC kinds for timestamptz.
			schedule.FromTime = DateTime.SpecifyKind(schedule.FromTime, DateTimeKind.Utc);
			schedule.ToTime = DateTime.SpecifyKind(schedule.ToTime, DateTimeKind.Utc);
			schedule.StartTime = DateTime.SpecifyKind(schedule.StartTime, DateTimeKind.Utc);
			schedule.LastRun = DateTime.SpecifyKind(schedule.LastRun, DateTimeKind.Utc);
			schedule.NextRun = DateTime.SpecifyKind(schedule.NextRun, DateTimeKind.Utc);
		}

		internal static void EnsureCreated(FuseCP.EnterpriseServer.Data.DbContext database, DateTime localNow)
		{
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			ScheduleTask task = database.Set<ScheduleTask>().SingleOrDefault(item => item.TaskId == TaskId);
			if (task == null)
			{
				database.Set<ScheduleTask>().Add(new ScheduleTask
				{
					TaskId = TaskId,
					TaskType = TaskType,
					RoleId = 1
				});
			}
			else if (task.TaskType != TaskType || task.RoleId != 1)
			{
				throw new InvalidOperationException("The Server certificate renewal task has unexpected scheduler metadata.");
			}

			var schedules = database.Set<Schedule>().Where(item => item.TaskId == TaskId).ToArray();
			if (schedules.Length > 1 || schedules.Any(item => item.PackageId != 1))
				throw new InvalidOperationException("The Server certificate renewal task has unexpected schedules.");

			if (schedules.Length == 0)
			{
				DateTime nextRun = localNow.Date.AddHours(2);
				if (nextRun <= localNow)
					nextRun = nextRun.AddDays(1);
				// The scheduler stores and compares local wall-clock values.
				DateTime startTime = DateTime.SpecifyKind(localNow.Date.AddHours(2), DateTimeKind.Utc);
				database.Set<Schedule>().Add(new Schedule
				{
					TaskId = TaskId,
					PackageId = 1,
					ScheduleName = "Renew Server Certificates",
					ScheduleTypeId = "Daily",
					Enabled = true,
					Interval = 0,
					FromTime = startTime,
					ToTime = startTime,
					StartTime = startTime,
					NextRun = DateTime.SpecifyKind(nextRun, DateTimeKind.Utc),
					PriorityId = "Normal",
					HistoriesNumber = 7,
					MaxExecutionTime = 3600,
					WeekMonthDay = 1
				});
			}
			else
			{
				schedules[0].Enabled = true;
				schedules[0].ScheduleTypeId = "Daily";
			}

			database.SaveChanges();
			transaction.Commit();
		}
	}
}
