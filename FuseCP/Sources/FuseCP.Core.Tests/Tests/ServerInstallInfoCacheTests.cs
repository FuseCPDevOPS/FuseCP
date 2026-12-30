// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerInstallInfoCacheTests
	{
		[TestMethod]
		public void TransportLevelFailuresAreRecognizedAcrossWrapping()
		{
			Assert.IsTrue(FuseCP.Core.ServerController.IsConnectivityFailure(new SocketException()));
			Assert.IsTrue(FuseCP.Core.ServerController.IsConnectivityFailure(new HttpRequestException("connect failed")));
			Assert.IsTrue(FuseCP.Core.ServerController.IsConnectivityFailure(new TimeoutException()));
			Assert.IsTrue(FuseCP.Core.ServerController.IsConnectivityFailure(new TaskCanceledException()));
			Assert.IsTrue(FuseCP.Core.ServerController.IsConnectivityFailure(
				new InvalidOperationException("wrapped", new HttpRequestException("inner"))));
		}

		[TestMethod]
		public void ApplicationFaultsAreNotTreatedAsConnectivityFailures()
		{
			Assert.IsFalse(FuseCP.Core.ServerController.IsConnectivityFailure(new InvalidOperationException("method not supported")));
			Assert.IsFalse(FuseCP.Core.ServerController.IsConnectivityFailure(new ArgumentException()));
			Assert.IsFalse(FuseCP.Core.ServerController.IsConnectivityFailure(null));
		}
	}
}