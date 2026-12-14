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

namespace FuseCP.UniversalInstaller;

/// <summary>
/// Minimal logging sink for the shared release-source code. The hosting application
/// (installer glue) wires the sinks at start so the shared library stays free of
/// installer logging dependencies; unwired sinks are silently ignored.
/// </summary>
public static class UpdateLog
{
	private static Action<string> infoSink;
	private static Action<string> startSink;
	private static Action<string> endSink;
	private static Action<string> writeSink;

	public static void WriteInfo(string message) => infoSink?.Invoke(message);
	public static void WriteStart(string message) => startSink?.Invoke(message);
	public static void WriteEnd(string message) => endSink?.Invoke(message);
	public static void Write(string message) => writeSink?.Invoke(message);

	public static void Wire(Action<string> info, Action<string> start, Action<string> end, Action<string> write)
	{
		infoSink = info;
		startSink = start;
		endSink = end;
		writeSink = write;
	}
}