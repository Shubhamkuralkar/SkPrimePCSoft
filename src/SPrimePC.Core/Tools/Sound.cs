using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SPrimePC.Core.Tools;

public static class Sound
{
    /// <summary>The processes that are playing or recording sound right now. Nothing is listened to.</summary>
    public static HashSet<int> Playing()
    {
        var ids = new HashSet<int>();
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
                using (device)
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                        using (var session = sessions[i])
                            if (session.State == AudioSessionState.AudioSessionStateActive) ids.Add((int)session.GetProcessID);
                }
        }
        catch (COMException) { /* no sound device */ }
        return ids;
    }
}
