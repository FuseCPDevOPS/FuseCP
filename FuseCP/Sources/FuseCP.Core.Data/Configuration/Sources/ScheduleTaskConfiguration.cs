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

// This file is auto generated, do not edit.
using System;
using System.Collections.Generic;
using FuseCP.Core.Data.Configuration;
using FuseCP.Core.Data.Entities;
using FuseCP.Core.Data.Extensions;
#if NetCore
using Microsoft.EntityFrameworkCore;
#endif
#if NetFX
using System.Data.Entity;
#endif

namespace FuseCP.Core.Data.Configuration;

public partial class ScheduleTaskConfiguration: EntityTypeConfiguration<ScheduleTask>
{
    public override void Configure() {

        #region Seed Data
        HasData(() => new ScheduleTask[] {
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_ACTIVATE_PAID_INVOICES", TaskType = "FuseCP.Ecommerce.EnterpriseServer.ActivatePaidInvoicesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_AUDIT_LOG_REPORT", RoleId = 3, TaskType = "FuseCP.Core.AuditLogReportTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_BACKUP", RoleId = 1, TaskType = "FuseCP.Core.BackupTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_BACKUP_DATABASE", RoleId = 3, TaskType = "FuseCP.Core.BackupDatabaseTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_CALCULATE_EXCHANGE_DISKSPACE", RoleId = 2, TaskType = "FuseCP.Core.CalculateExchangeDiskspaceTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_CALCULATE_PACKAGES_BANDWIDTH", RoleId = 1, TaskType = "FuseCP.Core.CalculatePackagesBandwidthTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_CALCULATE_PACKAGES_DISKSPACE", RoleId = 1, TaskType = "FuseCP.Core.CalculatePackagesDiskspaceTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_CANCEL_OVERDUE_INVOICES", TaskType = "FuseCP.Ecommerce.EnterpriseServer.CancelOverdueInvoicesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_CHECK_WEBSITE", RoleId = 3, TaskType = "FuseCP.Core.CheckWebSiteTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_CHECK_WEBSITES_SSL", RoleId = 3, TaskType = "FuseCP.Core.CheckWebsitesSslTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_DELETE_EXCHANGE_ACCOUNTS", RoleId = 3, TaskType = "FuseCP.Core.DeleteExchangeAccountsTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_DOMAIN_EXPIRATION", RoleId = 3, TaskType = "FuseCP.Core.DomainExpirationTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_DOMAIN_LOOKUP", RoleId = 1, TaskType = "FuseCP.Core.DomainLookupViewTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_FTP_FILES", RoleId = 3, TaskType = "FuseCP.Core.FTPFilesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_GENERATE_INVOICES", TaskType = "FuseCP.Ecommerce.EnterpriseServer.GenerateInvoicesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_HOSTED_SOLUTION_REPORT", RoleId = 2, TaskType = "FuseCP.Core.HostedSolutionReportTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_NOTIFY_OVERUSED_DATABASES", RoleId = 2, TaskType = "FuseCP.Core.NotifyOverusedDatabasesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_RUN_PAYMENT_QUEUE", TaskType = "FuseCP.Ecommerce.EnterpriseServer.RunPaymentQueueTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_RUN_SYSTEM_COMMAND", RoleId = 1, TaskType = "FuseCP.Core.RunSystemCommandTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_SEND_MAIL", RoleId = 3, TaskType = "FuseCP.Core.SendMailNotificationTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_SUSPEND_OVERDUE_INVOICES", TaskType = "FuseCP.Ecommerce.EnterpriseServer.SuspendOverdueInvoicesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_SUSPEND_PACKAGES", RoleId = 2, TaskType = "FuseCP.Core.SuspendOverusedPackagesTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_USER_PASSWORD_EXPIRATION_NOTIFICATION", RoleId = 1, TaskType = "FuseCP.Core.UserPasswordExpirationNotificationTask, FuseCP.Core.Code" },
            new ScheduleTask() { TaskId = "SCHEDULE_TASK_ZIP_FILES", RoleId = 3, TaskType = "FuseCP.Core.ZipFilesTask, FuseCP.Core.Code" }
        });
        #endregion

    }
}
