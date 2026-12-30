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
using System.Data;
using System.Configuration;
using System.Collections;
using System.Collections.Generic;
using System.Web;
using System.Web.Security;
using System.Web.UI;
using System.Web.UI.WebControls;
using System.Web.UI.WebControls.WebParts;
using System.Web.UI.HtmlControls;
using System.Xml;

using FuseCP.Core;

namespace FuseCP.Portal
{
    public partial class SpaceMenu : FuseCPModuleBase
    {
        DataSet myPackages;
        int currentPackage;

        private PackageContext cntx = null;

        protected void Page_Load(object sender, EventArgs e)
        {
            try
            {
                LoadSpaceMenu();
            }
            catch (AccessViolationException ex)
            {
                HandleLoadFailure(ex);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
            {
                HandleLoadFailure(ex);
            }
        }

        private void HandleLoadFailure(Exception ex)
        {
            PortalDiagnostics.LogWarning($"Failed to load hosting space menu for UserID={PanelSecurity.SelectedUserId}; hiding menu.", ex);
            Visible = false;
        }

        private void LoadSpaceMenu()
        {
            //PanelSecurity.SelectedUser.Role == UserRole.ResellerCSR ||
            //    PanelSecurity.SelectedUser.Role == UserRole.Reseller ||
            //    PanelSecurity.SelectedUser.Role == UserRole.ResellerHelpdesk ||

            if ( PanelSecurity.SelectedUser.Role == UserRole.Administrator)
            {
                Visible = false;
            }

            if (PanelSecurity.PackageId == 0)
            {
                myPackages = new PackagesHelper().GetMyPackages();
                DataTable packageTable = (myPackages != null && myPackages.Tables.Count > 0) ? myPackages.Tables[0] : null;
                //For selectedUser have Packages or not then HIDE Menu
                if (packageTable == null || packageTable.Rows.Count == 0)
                {
                    Visible = false;
                }

                int sessionUserId = Session["currentUser"] is int cu ? cu : -1;
                bool sessionUserMatches = sessionUserId == PanelSecurity.SelectedUserId;
                if ((Session["currentPackage"] == null || !sessionUserMatches) && packageTable != null && packageTable.Rows.Count > 0)
                {
                        Session["currentPackage"] = packageTable.Rows[0][0].ToString();
                        Session["currentUser"] = PanelSecurity.SelectedUserId;
                }
                currentPackage = Utils.ParseInt(Convert.ToString(Session["currentPackage"]), 0);
            }
            else
            { 
                currentPackage = PanelSecurity.PackageId; 
            }
            // load package context
            cntx = PackagesHelper.GetCachedPackageContext(currentPackage);

            // bind root node
            MenuItem rootItem = new MenuItem(locMenuTitle.Text);
            rootItem.Value = "Hosting Space Menu";
            rootItem.Selectable = false;

            menu.Items.Add(rootItem);

            BindMenu(rootItem.ChildItems, PortalUtils.GetModuleMenuItems(this));
        }

        private void BindMenu(MenuItemCollection items, XmlNodeList nodes)
        {
            foreach (XmlNode node in nodes)
            {
                string pageId = null;
                if (node.Attributes["pageID"] != null)
                    pageId = node.Attributes["pageID"].Value;

                if (!PortalUtils.PageExists(pageId))
                    continue;

                string currentPid = Request.QueryString.Get("pid");
                bool isCurrentVpsPage = !String.IsNullOrEmpty(currentPid)
                    && (currentPid.Equals("SpaceVPS2012", StringComparison.InvariantCultureIgnoreCase)
                        || currentPid.Equals("SpaceProxmox", StringComparison.InvariantCultureIgnoreCase));
                bool isVpsEntry = !String.IsNullOrEmpty(pageId)
                    && (pageId.Equals("SpaceVPS", StringComparison.InvariantCultureIgnoreCase)
                        || pageId.Equals("SpaceVPS2012", StringComparison.InvariantCultureIgnoreCase)
                        || pageId.Equals("SpaceProxmox", StringComparison.InvariantCultureIgnoreCase)
                        || pageId.Equals("SpaceVPSForPC", StringComparison.InvariantCultureIgnoreCase));

                // Avoid duplicate HyperV/VPS selection under Hosting Space when VPS menu is active.
                if (isCurrentVpsPage && isVpsEntry)
                    continue;

                string url = null;
                if (node.Attributes["url"] != null)
                    url = node.Attributes["url"].Value;

                string title = null;
                if (node.Attributes["title"] != null)
                    title = node.Attributes["title"].Value;

                string target = null;
                if (node.Attributes["target"] != null)
                    target = node.Attributes["target"].Value;

                string resourceGroup = null;
                if (node.Attributes["resourceGroup"] != null)
                    resourceGroup = node.Attributes["resourceGroup"].Value;

                string quota = null;
                if (node.Attributes["quota"] != null)
                    quota = node.Attributes["quota"].Value;

                bool disabled = false;
                if (node.Attributes["disabled"] != null)
                    disabled = Utils.ParseBool(node.Attributes["disabled"].Value, false);

                // get custom page parameters
                XmlNodeList xmlParameters = node.SelectNodes("Parameters/Add");
                List<string> parameters = new List<string>();
                foreach (XmlNode xmlParameter in xmlParameters)
                {
                    parameters.Add(xmlParameter.Attributes["name"].Value
                        + "=" + xmlParameter.Attributes["value"].Value);
                }

                // add menu item
                string pageUrl = !String.IsNullOrEmpty(url) ? url : PortalUtils.NavigatePageURL(
                    pageId, PortalUtils.SPACE_ID_PARAM, currentPackage.ToString(), parameters.ToArray());
                string pageName = !String.IsNullOrEmpty(title) ? title : PortalUtils.GetLocalizedPageName(pageId);
                MenuItem item = new MenuItem(pageName, pageId, "", disabled ? null : pageUrl);
                
                if (!String.IsNullOrEmpty(target))
                    item.Target = target;
                item.Selectable = !disabled;

                // check groups/quotas
                bool display = true;
                if (cntx != null)
                {
                    bool quotaEnabled = String.IsNullOrEmpty(quota);
                    if (!quotaEnabled)
                    {
                        quotaEnabled = cntx.Quotas.TryGetValue(quota, out var quotaValue) && quotaValue.QuotaAllocatedValue != 0;
                    }

                    display = (String.IsNullOrEmpty(resourceGroup)
                        || cntx.Groups.ContainsKey(resourceGroup)) &&
                        quotaEnabled;
                }

                if (display)
                {
                    // process nested menu items
                    XmlNodeList xmlNestedNodes = node.SelectNodes("MenuItems/MenuItem");
                    BindMenu(item.ChildItems, xmlNestedNodes);
                }
                //item.Text += displayValue;
                //Response.Write("DisplayValue :[" + displayValue + "] ");

                // Keep VPS pages owned by the VPS menu so the correct section expands.
                string pid = currentPid;
                bool isVpsPage = isCurrentVpsPage;

                if (!isVpsPage && pid != null && item.NavigateUrl.IndexOf(pid, StringComparison.InvariantCultureIgnoreCase) >= 0)
                {
                    item.Selected = true;
                }

                if (display && !(disabled && item.ChildItems.Count == 0))
                    items.Add(item);
            }
        }
    }
}
