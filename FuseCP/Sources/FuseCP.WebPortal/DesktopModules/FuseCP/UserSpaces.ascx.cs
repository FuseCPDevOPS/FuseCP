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
using System.Web;
using System.Web.Security;
using System.Web.UI;
using System.Web.UI.WebControls;
using System.Web.UI.WebControls.WebParts;
using System.Web.UI.HtmlControls;
using FCP = FuseCP.Core;

using FuseCP.Core;
using System.Xml;
using System.Collections.Generic;

namespace FuseCP.Portal
{
    public partial class UserSpaces : FuseCPModuleBase
    {
        XmlNodeList xmlIcons = null;
        DataSet myPackages;
        int currentPackage;
        int currentUser;
        
        protected void Page_Load(object sender, EventArgs e)
        {
            try
            {
                LoadSpaceData();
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
            PortalDiagnostics.LogWarning($"Failed to load hosting spaces for UserID={PanelSecurity.SelectedUserId}.", ex);
            ProcessException(ex);
        }

        private void LoadSpaceData()
        {
            ScriptManager.RegisterNamedClientScriptResource(Page, "jquery");
            // check for user
            bool isUser = PanelSecurity.SelectedUser.Role == UserRole.User;

            // load icons data
            xmlIcons = this.Module.SelectNodes("Group");

            if (isUser && xmlIcons != null)
            {
                
                if(!IsPostBack) 
                {
                    myPackages = new PackagesHelper().GetMyPackages();
                    DataTable packageTable = (myPackages != null && myPackages.Tables.Count > 0) ? myPackages.Tables[0] : null;
                    if (packageTable != null)
                    {
                        packageTable.DefaultView.Sort = "DefaultTopPackage DESC, PackageName ASC";//"DefaultTopPackage DESC, PackageId ASC";
                        ddlPackageSelect.DataSource = packageTable.DefaultView;
                        ddlPackageSelect.DataTextField = packageTable.Columns[2].ColumnName;
                        ddlPackageSelect.DataValueField = packageTable.Columns[0].ColumnName;
                        ddlPackageSelect.DataBind();
                    }
                    int sessionUserId = Session["currentUser"] is int cu ? cu : -1;
                    bool sessionUserMatches = sessionUserId == PanelSecurity.SelectedUserId;
                    if(Session["currentPackage"] == null || !sessionUserMatches) {
                        if(ddlPackageSelect.Items.Count > 0) {
                            Session["currentPackage"] = ddlPackageSelect.Items[0].Value;
                            Session["currentUser"] = PanelSecurity.SelectedUserId;
                        }
                    } else {
                        currentPackage = Utils.ParseInt(Session["currentPackage"].ToString(), 0);
                        currentUser = sessionUserId;
                        ddlPackageSelect.SelectedValue = currentPackage.ToString();
                    }
                }
                // USER
                UserPackagesPanel.Visible = true;
                if(ddlPackageSelect.UniqueID != Page.Request.Params["__EVENTTARGET"]) { 
                    if(ddlPackageSelect.Items.Count == 0) {
                        litEmptyList.Text = GetLocalizedString("gvPackages.Empty");
                        EmptyPackagesList.Visible = true;
                    } else {
                        ddlPackageSelect.Visible = true;
                        if (Session["currentPackage"] == null)
                        {
                            litEmptyList.Text = GetLocalizedString("gvPackages.Empty");
                            EmptyPackagesList.Visible = true;
                            return;
                        }

                        myPackages = new PackagesHelper().GetMyPackage(Utils.ParseInt(Session["currentPackage"].ToString(), 0));
                        if (myPackages != null && myPackages.Tables.Count != 0)
                        {
                            PackagesList.DataSource = myPackages;
                            PackagesList.DataBind();
                        }
                    }
                }
            }
            else
            {
                // ADMINS, RESELLERS
                ResellerPackagesPanel.Visible = true;
                gvPackages.PageSize = UsersHelper.GetDisplayItemsPerPage();
                gvPackages.Columns[1].Visible = (PanelSecurity.EffectiveUser.Role == UserRole.Administrator);
                if (!IsPostBack)
                    gvPackages.Sort("PackageName", SortDirection.Ascending);
            }

            // toggle button
            ButtonsPanel.Visible = (PanelSecurity.SelectedUserId != PanelSecurity.EffectiveUserId);
        }

        public string GetSpaceHomePageUrl(int spaceId)
        {
            return PortalUtils.GetSpaceHomePageUrl(spaceId);
        }
        public string GetOrgPageUrl(int spaceId)
        {
            string PID_SPACE_EXCHANGE_SERVER = "SpaceExchangeServer";
            return NavigatePageURL(PID_SPACE_EXCHANGE_SERVER, PortalUtils.SPACE_ID_PARAM, spaceId.ToString());
        }


        protected void odsPackages_Selected(object sender, ObjectDataSourceStatusEventArgs e)
        {
            if (e.Exception != null)
            {
                ProcessException(e.Exception);
                this.DisableControls = true;
                e.ExceptionHandled = true;
            }
        }

        protected void btnAddItem_Click(object sender, EventArgs e)
        {
            Response.Redirect(EditUrl(PortalUtils.USER_ID_PARAM, PanelSecurity.SelectedUserId.ToString(),
                "create_space"));
        }

        public MenuItemCollection GetIconsDataSource(int packageId)
        {
            // load package context
            PackageContext cntx = PackagesHelper.GetCachedPackageContext(packageId);

            // init collection
            MenuItemCollection items = new MenuItemCollection();

            if (xmlIcons == null)
                return items;

            // get icons list
            foreach (XmlNode xmlNode in xmlIcons)
            {
                MenuItem iconItem = CreateMenuItem(cntx, xmlNode);
                // create icon item
                if (iconItem == null)
                    continue;

                // add into list
                items.Add(iconItem);
            }

            return items;
        }



        public MenuItemCollection GetIconMenuItems(object menuItems)
        {
            return (MenuItemCollection)menuItems;
        }

        public bool IsIconMenuVisible(object menuItems)
        {
            return ((MenuItemCollection)menuItems).Count > 0;
        }

        public bool IsOrgPanelVisible(int packageId)
        {
            PackageContext cntx = PackagesHelper.GetCachedPackageContext(packageId);
            return cntx.Groups.ContainsKey(ResourceGroups.HostedOrganizations);
        }


        private MenuItem CreateMenuItem(PackageContext cntx, XmlNode xmlNode)
        {
            string pageId = GetXmlAttribute(xmlNode, "pageID");

            if (!PortalUtils.PageExists(pageId))
                return null;

            string url = GetXmlAttribute(xmlNode, "url");
            string title = GetXmlAttribute(xmlNode, "title");
            string imageUrl = GetXmlAttribute(xmlNode, "imageUrl");
            string target = GetXmlAttribute(xmlNode, "target");
            string resourceGroup = GetXmlAttribute(xmlNode, "resourceGroup");
            string quota = GetXmlAttribute(xmlNode, "quota");
            bool disabled = Utils.ParseBool(GetXmlAttribute(xmlNode, "disabled"), false);

            string titleresourcekey = GetXmlAttribute(xmlNode, "titleresourcekey");
            if (!String.IsNullOrEmpty(titleresourcekey))
                title = GetLocalizedString(titleresourcekey + ".Text");

            // get custom page parameters
            XmlNodeList xmlParameters = xmlNode.SelectNodes("Parameters/Add");
            List<string> parameters = new List<string>();
            foreach (XmlNode xmlParameter in xmlParameters)
            {
                parameters.Add(xmlParameter.Attributes["name"].Value
                    + "=" + xmlParameter.Attributes["value"].Value);
            }

            // add menu item
            string packageIdParam = cntx != null
                ? cntx.Package.PackageId.ToString()
                : PanelSecurity.PackageId.ToString();
            string pageUrl = !String.IsNullOrEmpty(url) ? url : PortalUtils.NavigatePageURL(
                pageId, PortalUtils.SPACE_ID_PARAM, packageIdParam, parameters.ToArray());
            string pageName = !String.IsNullOrEmpty(title) ? title : PortalUtils.GetLocalizedPageName(pageId);
            MenuItem item = new MenuItem(pageName, pageId, "", disabled ? null : pageUrl);
            item.ImageUrl = PortalUtils.GetThemedIcon(imageUrl);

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

            // process nested menu items
            XmlNodeList xmlMenuNodes = xmlNode.SelectNodes("Icon");
            if (xmlMenuNodes.Count==0)
                xmlMenuNodes = xmlNode.SelectNodes("MenuItems/MenuItem");
            foreach (XmlNode xmlMenuNode in xmlMenuNodes)
            {
                MenuItem menuItem = CreateMenuItem(cntx, xmlMenuNode);
                if (menuItem != null)
                    item.ChildItems.Add(menuItem);
            }

            // test
            //return item;

            if (display && !(disabled && item.ChildItems.Count == 0))
                return item;

            return null;
        }

        private string GetXmlAttribute(XmlNode node, string name)
        {
            return node.Attributes[name] != null ? node.Attributes[name].Value : null;
        }

        public void openSelectedPackage(Object sender, EventArgs e) {
            Session["currentPackage"] = int.Parse(ddlPackageSelect.SelectedValue);
            string rawUrl = Request.RawUrl;
            if (PortalUtils.IsLocalUrl(rawUrl))
                Response.Redirect(rawUrl);
        }
    }
}
