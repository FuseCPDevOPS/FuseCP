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
using System.ComponentModel.DataAnnotations.Schema;
#if NetCore
using Microsoft.EntityFrameworkCore;
#endif
#if NetFX
using System.Data.Entity;
#endif

namespace FuseCP.Core.Data.Configuration;

public partial class ResourceGroupConfiguration : EntityTypeConfiguration<ResourceGroup>
{
	public override void Configure()
	{
        if (IsCore && IsSqlite) Property(e => e.GroupName).HasColumnType("TEXT COLLATE NOCASE");

#if NetCore
        Property(e => e.GroupId).ValueGeneratedNever();
        Property(e => e.GroupOrder).HasDefaultValue(1);
#endif

        #region Seed Data
        HasData(() => new ResourceGroup[] {
            new ResourceGroup() { GroupId = 1, GroupController = "FuseCP.Core.OperatingSystemController", GroupName = "OS", GroupOrder = 1, ShowGroup = true },
            new ResourceGroup() { GroupId = 2, GroupController = "FuseCP.Core.WebServerController", GroupName = "Web", GroupOrder = 2, ShowGroup = true },
            new ResourceGroup() { GroupId = 3, GroupController = "FuseCP.Core.FtpServerController", GroupName = "FTP", GroupOrder = 3, ShowGroup = true },
            new ResourceGroup() { GroupId = 4, GroupController = "FuseCP.Core.MailServerController", GroupName = "Mail", GroupOrder = 4, ShowGroup = true },
            new ResourceGroup() { GroupId = 5, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2000", GroupOrder = 7, ShowGroup = true },
            new ResourceGroup() { GroupId = 6, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MySQL4", GroupOrder = 11, ShowGroup = true },
            new ResourceGroup() { GroupId = 7, GroupController = "FuseCP.Core.DnsServerController", GroupName = "DNS", GroupOrder = 17, ShowGroup = true },
            new ResourceGroup() { GroupId = 8, GroupController = "FuseCP.Core.StatisticsServerController", GroupName = "Statistics", GroupOrder = 18, ShowGroup = true },
            new ResourceGroup() { GroupId = 10, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2005", GroupOrder = 8, ShowGroup = true },
            new ResourceGroup() { GroupId = 11, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MySQL5", GroupOrder = 12, ShowGroup = true },
            new ResourceGroup() { GroupId = 12, GroupName = "Exchange", GroupOrder = 5, ShowGroup = true },
            new ResourceGroup() { GroupId = 13, GroupName = "Hosted Organizations", GroupOrder = 6, ShowGroup = true },
            new ResourceGroup() { GroupId = 20, GroupController = "FuseCP.Core.HostedSharePointServerController", GroupName = "Sharepoint Foundation Server", GroupOrder = 14, ShowGroup = true },
            new ResourceGroup() { GroupId = 22, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2008", GroupOrder = 9, ShowGroup = true },
            new ResourceGroup() { GroupId = 23, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2012", GroupOrder = 10, ShowGroup = true },
            new ResourceGroup() { GroupId = 30, GroupName = "VPS", GroupOrder = 19, ShowGroup = true },
            new ResourceGroup() { GroupId = 31, GroupName = "BlackBerry", GroupOrder = 21, ShowGroup = true },
            new ResourceGroup() { GroupId = 32, GroupName = "OCS", GroupOrder = 22, ShowGroup = true },
            new ResourceGroup() { GroupId = 33, GroupName = "VPS2012", GroupOrder = 20, ShowGroup = true },
            new ResourceGroup() { GroupId = 40, GroupName = "VPSForPC", GroupOrder = 20, ShowGroup = true },
            new ResourceGroup() { GroupId = 41, GroupName = "Lync", GroupOrder = 24, ShowGroup = true },
            new ResourceGroup() { GroupId = 44, GroupController = "FuseCP.Core.EnterpriseStorageController", GroupName = "EnterpriseStorage", GroupOrder = 26, ShowGroup = true },
            new ResourceGroup() { GroupId = 45, GroupName = "RDS", GroupOrder = 27, ShowGroup = true },
            new ResourceGroup() { GroupId = 46, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2014", GroupOrder = 10, ShowGroup = true },
            new ResourceGroup() { GroupId = 47, GroupName = "Service Levels", GroupOrder = 2, ShowGroup = true },
            new ResourceGroup() { GroupId = 49, GroupController = "FuseCP.Core.StorageSpacesController", GroupName = "StorageSpaceServices", GroupOrder = 26, ShowGroup = true },
            new ResourceGroup() { GroupId = 50, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MariaDB", GroupOrder = 11, ShowGroup = true },
            new ResourceGroup() { GroupId = 52, GroupName = "SfB", GroupOrder = 26, ShowGroup = true },
            new ResourceGroup() { GroupId = 61, GroupName = "MailFilters", GroupOrder = 5, ShowGroup = true },
            new ResourceGroup() { GroupId = 71, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2016", GroupOrder = 10, ShowGroup = true },
            new ResourceGroup() { GroupId = 72, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2017", GroupOrder = 10, ShowGroup = true },
            new ResourceGroup() { GroupId = 73, GroupController = "FuseCP.Core.HostedSharePointServerEntController", GroupName = "Sharepoint Enterprise Server", GroupOrder = 15, ShowGroup = true },
            new ResourceGroup() { GroupId = 74, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2019", GroupOrder = 10, ShowGroup = true },
			new ResourceGroup() { GroupId = 75, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2022", GroupOrder = 10, ShowGroup = true },
			new ResourceGroup() { GroupId = 76, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MsSQL2025", GroupOrder = 10, ShowGroup = true },
			new ResourceGroup() { GroupId = 90, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MySQL8", GroupOrder = 12, ShowGroup = true },
			new ResourceGroup() { GroupId = 91, GroupController = "FuseCP.Core.DatabaseServerController", GroupName = "MySQL9", GroupOrder = 12, ShowGroup = true },
            new ResourceGroup() { GroupId = 167, GroupName = "Proxmox", GroupOrder = 20, ShowGroup = true }
        });
        #endregion
    }
}
