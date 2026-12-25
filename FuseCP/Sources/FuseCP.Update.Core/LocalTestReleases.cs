// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FuseCP.UniversalInstaller;

public static class LocalTestReleases
{
	private static readonly Uri BaseUri = new("https://local-test.invalid/releases/");

	public static IReleaseSource Create(string directory)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);
		var client = new HttpClient(new LocalFilesHandler(Path.GetFullPath(directory)));
		return new StableMirrorReleases(BaseUri, client, ownsClient: true);
	}

	private sealed class LocalFilesHandler : HttpMessageHandler
	{
		private readonly string directory;

		public LocalFilesHandler(string directory) => this.directory = directory;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (request.Method != HttpMethod.Get || request.RequestUri == null ||
				request.RequestUri.Scheme != BaseUri.Scheme || request.RequestUri.Host != BaseUri.Host ||
				request.RequestUri.Port != BaseUri.Port || !string.IsNullOrEmpty(request.RequestUri.Query) ||
				!string.IsNullOrEmpty(request.RequestUri.Fragment))
				throw new InvalidOperationException("Invalid local test package request.");

			var path = request.RequestUri.AbsolutePath;
			if (!Regex.IsMatch(path, @"\A/releases/(?:latest\.json|v[0-9]+\.[0-9]+\.[0-9]+/[A-Za-z0-9._-]+)\z"))
				throw new InvalidDataException("Invalid local test package path.");
			var relative = path.Substring("/releases/".Length).Replace('/', Path.DirectorySeparatorChar);
			var file = Path.Join(directory, relative);
			var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
			try
			{
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				stream.Dispose();
				throw;
			}
		}
	}
}
