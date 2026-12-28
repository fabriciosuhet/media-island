using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MediaIsland.Services;

public sealed record VolumeSnapshot(float Level, bool IsMuted, string TargetName, bool IsPerApp);

public sealed class WasapiVolumeService
{
    private static readonly string[] KnownBrowserProcesses =
    [
        "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "zen", "arc", "waterfox", "floorp", "thorium"
    ];

    public VolumeSnapshot GetVolume(string? sourceAppId)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            var matched = FindMatchingSessions(device, sourceAppId, out string targetName);
            if (matched.Count > 0)
            {
                // Read volume from the first active session (or first matched session)
                var primary = matched.FirstOrDefault(s => s.State == AudioSessionState.AudioSessionStateActive) ?? matched[0];
                float vol = Math.Clamp(primary.SimpleAudioVolume.Volume, 0f, 1f);
                bool muted = primary.SimpleAudioVolume.Mute;
                return new VolumeSnapshot(vol, muted, targetName, IsPerApp: true);
            }

            // Graceful fallback to system master volume when no matching app audio session exists yet
            float masterVol = Math.Clamp(device.AudioEndpointVolume.MasterVolumeLevelScalar, 0f, 1f);
            bool masterMuted = device.AudioEndpointVolume.Mute;
            return new VolumeSnapshot(masterVol, masterMuted, "Sistema", IsPerApp: false);
        }
        catch
        {
            return new VolumeSnapshot(1f, false, "Sistema", IsPerApp: false);
        }
    }

    public VolumeSnapshot SetVolume(string? sourceAppId, float newLevel)
    {
        float clamped = Math.Clamp(newLevel, 0f, 1f);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            var matched = FindMatchingSessions(device, sourceAppId, out string targetName);
            if (matched.Count > 0)
            {
                foreach (var session in matched)
                {
                    session.SimpleAudioVolume.Volume = clamped;
                    if (clamped > 0.001f && session.SimpleAudioVolume.Mute)
                        session.SimpleAudioVolume.Mute = false;
                }
                return new VolumeSnapshot(clamped, false, targetName, IsPerApp: true);
            }

            device.AudioEndpointVolume.MasterVolumeLevelScalar = clamped;
            if (clamped > 0.001f && device.AudioEndpointVolume.Mute)
                device.AudioEndpointVolume.Mute = false;

            return new VolumeSnapshot(clamped, false, "Sistema", IsPerApp: false);
        }
        catch
        {
            return new VolumeSnapshot(clamped, false, "Sistema", IsPerApp: false);
        }
    }

    public VolumeSnapshot AdjustVolume(string? sourceAppId, float delta)
    {
        var current = GetVolume(sourceAppId);
        float target = Math.Clamp(MathF.Round((current.Level + delta) * 100f) / 100f, 0f, 1f);
        return SetVolume(sourceAppId, target);
    }

    public VolumeSnapshot ToggleMute(string? sourceAppId)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            var matched = FindMatchingSessions(device, sourceAppId, out string targetName);
            if (matched.Count > 0)
            {
                var primary = matched.FirstOrDefault(s => s.State == AudioSessionState.AudioSessionStateActive) ?? matched[0];
                bool newMute = !primary.SimpleAudioVolume.Mute;
                foreach (var session in matched)
                {
                    session.SimpleAudioVolume.Mute = newMute;
                }
                return new VolumeSnapshot(Math.Clamp(primary.SimpleAudioVolume.Volume, 0f, 1f), newMute, targetName, IsPerApp: true);
            }

            bool newMasterMute = !device.AudioEndpointVolume.Mute;
            device.AudioEndpointVolume.Mute = newMasterMute;
            return new VolumeSnapshot(Math.Clamp(device.AudioEndpointVolume.MasterVolumeLevelScalar, 0f, 1f), newMasterMute, "Sistema", IsPerApp: false);
        }
        catch
        {
            return new VolumeSnapshot(1f, false, "Sistema", IsPerApp: false);
        }
    }

    private static List<AudioSessionControl> FindMatchingSessions(MMDevice device, string? sourceAppId, out string targetName)
    {
        targetName = "Sistema";
        var results = new List<AudioSessionControl>();
        var candidateNames = ResolveCandidateProcessNames(sourceAppId);

        var sessions = device.AudioSessionManager.Sessions;
        var allNonSystem = new List<(AudioSessionControl Session, string ProcName)>();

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

        // 1. Exact match against candidate process names from SMTC SourceAppUserModelId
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
        }

        // 2. Fallback: find an actively playing browser audio session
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

        // 3. Fallback: any browser session present (even if currently paused)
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
