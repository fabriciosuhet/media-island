using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MediaIsland.Services;

public sealed record VolumeSnapshot(float Level, bool IsMuted, string TargetName, bool IsPerApp, bool IsAvailable = true);

public sealed class WasapiVolumeService
{
    private static readonly string[] KnownBrowserProcesses =
    [
        "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "zen", "arc", "waterfox", "floorp", "thorium"
    ];

    public VolumeSnapshot GetVolume(string? sourceAppId, bool spotifyOnlyMode = false)
    {
        string fallbackTarget = GetUnavailableTargetName(sourceAppId, spotifyOnlyMode);
        List<MMDevice>? devices = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            devices = EnumerateActiveRenderDevices(enumerator);

            var matched = FindMatchingSessions(devices, sourceAppId, spotifyOnlyMode, out string targetName);
            if (matched.Count > 0)
            {
                // Read volume from the first active session (or first matched session)
                var primary = matched.FirstOrDefault(s => s.State == AudioSessionState.AudioSessionStateActive) ?? matched[0];
                float vol = Math.Clamp(primary.SimpleAudioVolume.Volume, 0f, 1f);
                bool muted = primary.SimpleAudioVolume.Mute;
                return new VolumeSnapshot(vol, muted, targetName, IsPerApp: true, IsAvailable: true);
            }

            // Never fall back to Windows system master volume — keep control strictly per-app
            return new VolumeSnapshot(0f, false, fallbackTarget, IsPerApp: true, IsAvailable: false);
        }
        catch
        {
            return new VolumeSnapshot(0f, false, fallbackTarget, IsPerApp: true, IsAvailable: false);
        }
        finally
        {
            DisposeDevices(devices);
        }
    }

    public VolumeSnapshot SetVolume(string? sourceAppId, float newLevel, bool spotifyOnlyMode = false)
    {
        float clamped = Math.Clamp(newLevel, 0f, 1f);
        string fallbackTarget = GetUnavailableTargetName(sourceAppId, spotifyOnlyMode);
        List<MMDevice>? devices = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            devices = EnumerateActiveRenderDevices(enumerator);

            var matched = FindMatchingSessions(devices, sourceAppId, spotifyOnlyMode, out string targetName);
            if (matched.Count > 0)
            {
                foreach (var session in matched)
                {
                    session.SimpleAudioVolume.Volume = clamped;
                    if (clamped > 0.001f && session.SimpleAudioVolume.Mute)
                        session.SimpleAudioVolume.Mute = false;
                }
                return new VolumeSnapshot(clamped, false, targetName, IsPerApp: true, IsAvailable: true);
            }

            // Never modify Windows system master volume when the target app has no active audio session
            return new VolumeSnapshot(0f, false, fallbackTarget, IsPerApp: true, IsAvailable: false);
        }
        catch
        {
            return new VolumeSnapshot(0f, false, fallbackTarget, IsPerApp: true, IsAvailable: false);
        }
        finally
        {
            DisposeDevices(devices);
        }
    }

    public VolumeSnapshot AdjustVolume(string? sourceAppId, float delta, bool spotifyOnlyMode = false)
    {
        var current = GetVolume(sourceAppId, spotifyOnlyMode);
        if (!current.IsAvailable)
            return current;

        float target = Math.Clamp(MathF.Round((current.Level + delta) * 100f) / 100f, 0f, 1f);
        return SetVolume(sourceAppId, target, spotifyOnlyMode);
    }

    public VolumeSnapshot ToggleMute(string? sourceAppId, bool spotifyOnlyMode = false)
    {
        string fallbackTarget = GetUnavailableTargetName(sourceAppId, spotifyOnlyMode);
        List<MMDevice>? devices = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            devices = EnumerateActiveRenderDevices(enumerator);

            var matched = FindMatchingSessions(devices, sourceAppId, spotifyOnlyMode, out string targetName);
            if (matched.Count > 0)
            {
                var primary = matched.FirstOrDefault(s => s.State == AudioSessionState.AudioSessionStateActive) ?? matched[0];
                bool newMute = !primary.SimpleAudioVolume.Mute;
                foreach (var session in matched)
                {
                    session.SimpleAudioVolume.Mute = newMute;
                }
                return new VolumeSnapshot(Math.Clamp(primary.SimpleAudioVolume.Volume, 0f, 1f), newMute, targetName, IsPerApp: true, IsAvailable: true);
            }

            // Never mute the Windows system master volume
            return new VolumeSnapshot(0f, false, fallbackTarget, IsPerApp: true, IsAvailable: false);
        }
        catch
        {
            return new VolumeSnapshot(0f, false, fallbackTarget, IsPerApp: true, IsAvailable: false);
        }
        finally
        {
            DisposeDevices(devices);
        }
    }

    private static List<MMDevice> EnumerateActiveRenderDevices(MMDeviceEnumerator enumerator)
    {
        var ordered = new List<MMDevice>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDefault(Role role)
        {
            try
            {
                var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
                if (dev is not null)
                {
                    if (seenIds.Add(dev.ID))
                        ordered.Add(dev);
                    else
                        dev.Dispose();
                }
            }
            catch
            {
                // Default endpoint for this role may not exist
            }
        }

        TryAddDefault(Role.Multimedia);
        TryAddDefault(Role.Communications);

        try
        {
            var all = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var dev in all)
            {
                if (seenIds.Add(dev.ID))
                    ordered.Add(dev);
                else
                    dev.Dispose();
            }
        }
        catch
        {
            // Ignore enumeration failures on secondary devices
        }

        return ordered;
    }

    private static void DisposeDevices(List<MMDevice>? devices)
    {
        if (devices is null)
            return;

        foreach (var dev in devices)
        {
            try { dev.Dispose(); } catch { }
        }
    }

    private static string GetUnavailableTargetName(string? sourceAppId, bool spotifyOnlyMode)
    {
        if (!string.IsNullOrWhiteSpace(sourceAppId))
            return SmtcService.FormatSourceName(sourceAppId);

        return spotifyOnlyMode ? "Spotify" : "Mídia";
    }

    private static List<AudioSessionControl> FindMatchingSessions(
        List<MMDevice> devices,
        string? sourceAppId,
        bool spotifyOnlyMode,
        out string targetName)
    {
        targetName = GetUnavailableTargetName(sourceAppId, spotifyOnlyMode);
        var results = new List<AudioSessionControl>();
        var candidateNames = ResolveCandidateProcessNames(sourceAppId);

        var allNonSystem = new List<(AudioSessionControl Session, string ProcName)>();

        foreach (var device in devices)
        {
            try
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    var s = sessions[i];
                    if (s.IsSystemSoundsSession)
                        continue;

                    string procName = GetProcessNameSafe((int)s.GetProcessID, s.GetSessionIdentifier);
                    if (string.IsNullOrEmpty(procName))
                        continue;

                    allNonSystem.Add((s, procName));
                }
            }
            catch
            {
                // Skip devices whose audio session manager cannot be queried
            }
        }

        // 1. Exact match against candidate process names from SMTC SourceAppUserModelId / Spotify Bridge browser
        if (candidateNames.Count > 0)
        {
            foreach (var (session, procName) in allNonSystem)
            {
                if (candidateNames.Contains(procName, StringComparer.OrdinalIgnoreCase))
                {
                    results.Add(session);
                }
            }

            if (results.Count > 0)
            {
                targetName = SmtcService.FormatSourceName(sourceAppId ?? results[0].DisplayName);
                return results;
            }

            // Do not hijack another app or browser when a specific source app was requested
            return results;
        }

        // 2. When no sourceAppId is known yet in SpotifyOnlyMode, only match Spotify desktop app if present
        if (spotifyOnlyMode)
        {
            foreach (var (session, procName) in allNonSystem)
            {
                if (procName.Equals("spotify", StringComparison.OrdinalIgnoreCase))
                    results.Add(session);
            }

            if (results.Count > 0)
            {
                targetName = "Spotify";
                return results;
            }

            return results;
        }

        // 3. Non-SpotifyOnly fallback when no SMTC session exists yet: prefer an actively playing browser session
        var activeBrowser = allNonSystem.FirstOrDefault(x =>
            x.Session.State == AudioSessionState.AudioSessionStateActive &&
            KnownBrowserProcesses.Contains(x.ProcName, StringComparer.OrdinalIgnoreCase));

        if (activeBrowser.Session is not null)
        {
            string browserProc = activeBrowser.ProcName;
            foreach (var (session, procName) in allNonSystem)
            {
                if (procName.Equals(browserProc, StringComparison.OrdinalIgnoreCase))
                    results.Add(session);
            }
            targetName = SmtcService.FormatSourceName(browserProc);
            return results;
        }

        // 4. Fallback: any browser session present (even if currently paused)
        var anyBrowser = allNonSystem.FirstOrDefault(x =>
            KnownBrowserProcesses.Contains(x.ProcName, StringComparer.OrdinalIgnoreCase));

        if (anyBrowser.Session is not null)
        {
            string browserProc = anyBrowser.ProcName;
            foreach (var (session, procName) in allNonSystem)
            {
                if (procName.Equals(browserProc, StringComparison.OrdinalIgnoreCase))
                    results.Add(session);
            }
            targetName = SmtcService.FormatSourceName(browserProc);
            return results;
        }

        return results;
    }

    private static List<string> ResolveCandidateProcessNames(string? sourceAppId)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(sourceAppId))
            return names;

        string lower = sourceAppId.ToLowerInvariant();
        if (lower.Contains("chrome")) names.Add("chrome");
        if (lower.Contains("msedge") || lower.Contains("edge")) names.Add("msedge");
        if (lower.Contains("brave")) names.Add("brave");
        if (lower.Contains("firefox") || lower.Contains("308046b0af4a39cb")) names.Add("firefox");
        if (lower.Contains("opera")) names.Add("opera");
        if (lower.Contains("vivaldi")) names.Add("vivaldi");
        if (lower.Contains("zen")) names.Add("zen");
        if (lower.Contains("arc")) names.Add("arc");
        if (lower.Contains("spotify")) names.Add("spotify");
        if (lower.Contains("vlc")) names.Add("vlc");

        // Also extract direct executable name if present (e.g. "myapp.exe")
        string trimmed = sourceAppId;
        int bang = trimmed.IndexOf('!');
        if (bang > 0) trimmed = trimmed[..bang];
        int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        if (slash >= 0 && slash < trimmed.Length - 1) trimmed = trimmed[(slash + 1)..];
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        if (!string.IsNullOrWhiteSpace(trimmed) && !names.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            names.Add(trimmed);

        return names;
    }

    private static string GetProcessNameSafe(int pid, string? sessionIdentifier)
    {
        if (pid > 0)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!string.IsNullOrWhiteSpace(proc.ProcessName))
                    return proc.ProcessName;
            }
            catch
            {
                // Process might have elevated permissions or just exited
            }
        }

        if (!string.IsNullOrWhiteSpace(sessionIdentifier))
        {
            int exeIdx = sessionIdentifier.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
            {
                string beforeExe = sessionIdentifier[..exeIdx];
                int lastSlash = Math.Max(beforeExe.LastIndexOf('\\'), beforeExe.LastIndexOf('/'));
                if (lastSlash >= 0 && lastSlash < beforeExe.Length - 1)
                    return beforeExe[(lastSlash + 1)..];
            }
        }

        return string.Empty;
    }
}
