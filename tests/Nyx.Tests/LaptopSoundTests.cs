using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class LaptopSoundTests
{
    /// <summary>Needs a sound output; on a machine without one (CI) there is nothing to send.</summary>
    [HandsOnFact]
    public async Task The_laptops_sound_streams_sealed()
    {
        bool before;
        using (var dev = Device())
        {
            if (dev == null) return;
            before = dev.Muted;
        }
        var key = RandomNumberGenerator.GetBytes(32);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var sound = new LaptopSound(key);
        sound.Follow(SoundWay.Laptop, () => null); // (nothing that plays on this machine right now is moved)
        var run = sound.RunAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        using (var phone = await listener.AcceptTcpClientAsync())
        {
            var net = phone.GetStream();
            using var gcm = new AesGcm(key, 16);
            long last = 0;
            for (int i = 0; i < 2; i++) // quiet laptops still send a frame a second
            {
                var len = new byte[4];
                await net.ReadExactlyAsync(len).AsTask().WaitAsync(TimeSpan.FromSeconds(8));
                Assert.Equal(12 + LaptopSound.FrameBytes + 16, BinaryPrimitives.ReadInt32BigEndian(len));
                var f = new byte[12 + LaptopSound.FrameBytes + 16];
                await net.ReadExactlyAsync(f);
                var pcm = new byte[LaptopSound.FrameBytes];
                gcm.Decrypt(f.AsSpan(0, 12), f.AsSpan(12, pcm.Length), f.AsSpan(12 + pcm.Length, 16), pcm);
                long counter = BinaryPrimitives.ReadInt64BigEndian(f.AsSpan(4, 8));
                Assert.True(counter > last);
                last = counter;
            }
            using (var dev = Device()) Assert.Equal(before, dev!.Muted); // the laptop's own volume isn't touched
            sound.Stop();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        listener.Stop();
        Assert.False(sound.Running);
        using (var dev = Device()) Assert.Equal(before, dev!.Muted);
    }

    static SoundDevice? Device()
    {
        try { return SoundDevice.Default(); } catch { return null; }
    }
}
