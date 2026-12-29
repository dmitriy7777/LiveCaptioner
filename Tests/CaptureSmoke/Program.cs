using System.Threading;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        Probe("STA");
        var worker = new Thread(() => Probe("MTA"));
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start(); worker.Join();
        return 0;
    }

    private static void Probe(string apartment)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        Console.WriteLine($"{apartment} default: {defaultDevice.FriendlyName}, state={defaultDevice.State}");
        if (apartment == "STA")
        {
            foreach (var role in new[] { Role.Console, Role.Multimedia, Role.Communications })
            {
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
                Console.WriteLine($"Role {role}: {device.FriendlyName}, same={device.ID == defaultDevice.ID}");
            }
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                Console.WriteLine($"Active output: {device.FriendlyName}");
        }
        foreach (var native in new[] { false, true })
        {
            try
            {
                using var capture = native ? new NativeLoopback(defaultDevice) : new WasapiLoopbackCapture(defaultDevice);
                capture.StartRecording();
                Thread.Sleep(250);
                capture.StopRecording();
                Console.WriteLine($"{apartment} nativeFlags={native}: Start/Stop succeeded, format={capture.WaveFormat}.");
            }
            catch (Exception ex) { Console.WriteLine($"{apartment} nativeFlags={native}: 0x{ex.HResult:X8} {ex.Message}"); }
        }
    }
}

internal sealed class NativeLoopback(MMDevice device) : WasapiLoopbackCapture(device)
{
    protected override AudioClientStreamFlags GetAudioClientStreamFlags() => AudioClientStreamFlags.Loopback;
}
