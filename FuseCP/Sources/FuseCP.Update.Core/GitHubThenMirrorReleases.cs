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
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FuseCP.UniversalInstaller;

/// <summary>
/// Routes release discovery through GitHub first and automatically falls back to the
/// supplied secondary source (the stable mirror) when GitHub fails or yields no
/// results, matching the portal Auto Update feed semantics. Downloads always keep the
/// origin pinned by the selected package and never switch source mid-transfer.
/// </summary>
public sealed class GitHubThenMirrorReleases : IReleaseSource
{
	private readonly IReleaseSource primary;
	private readonly Func<IReleaseSource> fallbackFactory;
	private IReleaseSource fallback;

	public GitHubThenMirrorReleases(IReleaseSource primary, Func<IReleaseSource> fallbackFactory)
	{
		this.primary = primary ?? throw new ArgumentNullException(nameof(primary));
		this.fallbackFactory = fallbackFactory ?? throw new ArgumentNullException(nameof(fallbackFactory));
	}

	public void Dispose()
	{
		primary.Dispose();
		fallback?.Dispose();
	}

	private async Task<T> WithFallbackAsync<T>(Func<IReleaseSource, Task<T>> operation, Func<T, bool> isEmpty = null)
	{
		try
		{
			var result = await operation(primary);
			if (isEmpty == null || !isEmpty(result))
				return result;
			UpdateLog.WriteInfo("The GitHub release source returned no results; falling back to the stable mirror.");
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			UpdateLog.WriteInfo($"The GitHub release source failed ({ex.Message}); falling back to the stable mirror.");
		}
		var secondary = fallback ?? fallbackFactory();
		if (secondary == null)
			throw new InvalidOperationException("The stable mirror release source is unavailable.");
		fallback = secondary;
		return await operation(secondary);
	}

	public Task<List<ComponentInfo>> GetAvailableComponentsAsync() =>
		WithFallbackAsync(source => source.GetAvailableComponentsAsync(), list => list == null || list.Count == 0);

	public Task<ComponentUpdateInfo> GetComponentUpdateAsync(string componentCode, string version) =>
		WithFallbackAsync(source => source.GetComponentUpdateAsync(componentCode, version), info => info == null);

	public Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string componentCode) =>
		WithFallbackAsync(source => source.GetLatestComponentUpdateAsync(componentCode), info => info == null);

	public Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string componentCode, string version) =>
		WithFallbackAsync(source => source.GetReleaseFileInfoAsync(componentCode, version), info => info == null);

	public Task DownloadAsync(RemoteFile file, string destination, Action<long, long> progress, CancellationToken cancellationToken) =>
		primary.DownloadAsync(file, destination, progress, cancellationToken);
}