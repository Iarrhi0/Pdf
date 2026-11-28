using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EpisodeSearchVideo.Services;

public sealed class CpuMonitor
{
	private struct FILETIME
	{
		public uint Low;

		public uint High;

		public ulong Value => ((ulong)High << 32) | Low;
	}

	private readonly Process _process = Process.GetCurrentProcess();

	private TimeSpan _lastProcessCpu;

	private DateTime _lastWall = DateTime.UtcNow;

	private ulong _lastIdle;

	private ulong _lastKernel;

	private ulong _lastUser;

	public CpuMonitor()
	{
		_lastProcessCpu = _process.TotalProcessorTime;
		ReadSystem(out _lastIdle, out _lastKernel, out _lastUser);
	}

	public (double AppCpu, double SystemCpu, double RamMb) Sample()
	{
		_process.Refresh();
		DateTime utcNow = DateTime.UtcNow;
		TimeSpan totalProcessorTime = _process.TotalProcessorTime;
		double num = Math.Max(0.001, (utcNow - _lastWall).TotalSeconds);
		double item = Math.Clamp((totalProcessorTime - _lastProcessCpu).TotalSeconds / num / (double)Math.Max(1, Environment.ProcessorCount) * 100.0, 0.0, 100.0);
		_lastProcessCpu = totalProcessorTime;
		_lastWall = utcNow;
		double item2 = 0.0;
		if (ReadSystem(out var idle, out var kernel, out var user))
		{
			ulong num2 = idle - _lastIdle;
			ulong num3 = kernel - _lastKernel;
			ulong num4 = user - _lastUser;
			ulong num5 = num3 + num4;
			if (num5 != 0)
			{
				item2 = Math.Clamp((double)(num5 - num2) * 100.0 / (double)num5, 0.0, 100.0);
			}
			_lastIdle = idle;
			_lastKernel = kernel;
			_lastUser = user;
		}
		return (AppCpu: item, SystemCpu: item2, RamMb: (double)_process.WorkingSet64 / 1024.0 / 1024.0);
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

	private static bool ReadSystem(out ulong idle, out ulong kernel, out ulong user)
	{
		if (GetSystemTimes(out var idle2, out var kernel2, out var user2))
		{
			idle = idle2.Value;
			kernel = kernel2.Value;
			user = user2.Value;
			return true;
		}
		idle = (kernel = (user = 0uL));
		return false;
	}
}
