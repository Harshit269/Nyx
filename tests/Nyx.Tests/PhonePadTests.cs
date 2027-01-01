using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>With a made-up port: no controller is plugged into this PC.</summary>
public class PhonePadTests
{
    sealed class Port : IPadPort
    {
        public static ConcurrentQueue<string> Log = new();
        public string? Why;
        public Action<byte, byte>? Shake;
        public bool Ok = true;
        public string? Plug(PadKind kind, Action<byte, byte> rumble) { Log.Enqueue("plug " + kind); Shake = rumble; return Why; }
        public bool Submit(PadState s) { Log.Enqueue($"{s.Buttons:x} {s.Lx}"); return Ok; }
        public void Unplug() => Log.Enqueue("unplug");
        public void Dispose() { }
    }

    readonly Port _port = new();
    readonly ConcurrentQueue<JsonObject> _told = new();
    readonly PhonePad _pad;
    public PhonePadTests() { Port.Log = new(); _pad = new PhonePad(() => _port, _told.Enqueue, 150); }

    static JsonObject On(string k = "xbox") => new() { ["t"] = "pad_on", ["kind"] = k };
    static JsonObject Pad(int b, int lx = 0) => new() { ["t"] = "pad", ["b"] = b, ["lx"] = lx };
    static void Until(Func<bool> ok) { for (int i = 0; i < 300 && !ok(); i++) Thread.Sleep(10); Assert.True(ok(), string.Join(", ", Port.Log)); }

    [Fact]
    public void Plays_in_order_and_comes_out()
    {
        _pad.Add(On()); _pad.Add(Pad(0x1000)); _pad.Add(Pad(0)); _pad.Add(new JsonObject { ["t"] = "pad_off" });
        Until(() => Port.Log.Contains("unplug"));
        Assert.Equal(new[] { "plug Xbox", "1000 0", "0 0", "unplug" }, Port.Log);
        Assert.True((bool)_told.First()["on"]!);
        _pad.Dispose();
    }

    [Fact]
    public void A_quiet_phone_lets_go()
    {
        _pad.Add(On()); _pad.Add(Pad(0, 32767));
        Until(() => Port.Log.Contains("0 0"));
        _pad.Dispose();
        Assert.Equal("unplug", Port.Log.Last());
    }

    [Fact]
    public void Link_gone_or_not_allowed_takes_it_out()
    {
        _pad.Add(On()); _pad.Add(Pad(1));
        Until(() => Port.Log.Contains("1 0"));
        _pad.Release();
        Until(() => Port.Log.Contains("unplug"));
        _pad.Add(Pad(2)); // not plugged in: nothing
        Thread.Sleep(60);
        Assert.DoesNotContain("2 0", Port.Log);
        // the phone hears once that it has to plug in again
        _pad.Add(Pad(4));
        Until(() => _told.Any(t => t["why"]?.ToString() == "gone"));
        Thread.Sleep(60);
        Assert.Single(_told, t => t["why"]?.ToString() == "gone");
        _pad.Add(On()); _pad.Add(Pad(8));
        Until(() => Port.Log.Contains("8 0"));
        _pad.Dispose();
    }

    [Fact]
    public void Changing_kind_plugs_the_other_in()
    {
        _pad.Add(On()); _pad.Add(On()); _pad.Add(On("ps4"));
        Until(() => Port.Log.Contains("plug Ps4"));
        Assert.Equal(new[] { "plug Xbox", "unplug", "plug Ps4" }, Port.Log);
        _pad.Dispose();
    }

    [Fact]
    public void No_driver_is_said()
    {
        _port.Why = "driver";
        _pad.Add(On()); _pad.Add(Pad(1));
        Until(() => !_told.IsEmpty);
        Assert.False((bool)_told.First()["on"]!);
        Assert.Equal("driver", _told.First()["why"]!.ToString());
        Assert.DoesNotContain("1 0", Port.Log);
        _pad.Dispose();
    }

    [Fact]
    public void Shaking_reaches_the_phone()
    {
        _pad.Add(On());
        Until(() => _port.Shake != null);
        _port.Shake!(200, 10);
        Until(() => _told.Any(m => m["t"]!.ToString() == "pad_rumble" && (int)m["l"]! == 200));
        _pad.Dispose();
    }

    [Fact]
    public void Nonsense_is_clamped()
    {
        var s = PadState.From(new JsonObject { ["b"] = 0x7FFFFFFF, ["lt"] = 999, ["rt"] = -5, ["lx"] = 1000000000, ["ly"] = "no", ["rx"] = -99999999 });
        Assert.Equal((0xFFFF, (byte)255, (byte)0, (short)32767, (short)0, (short)-32767), (s.Buttons, s.Lt, s.Rt, s.Lx, s.Ly, s.Rx));
        Assert.Equal(12, s.Xbox().Length);
        Assert.Equal(0, BitConverter.ToUInt16(s.Xbox(), 0) & PadState.Touch); // an Xbox pad has no touchpad
    }

    [Fact]
    public void Ps4_report_at_rest_and_pressed()
    {
        Assert.Equal(new byte[] { 128, 128, 128, 128, 8, 0, 0, 0, 0, 0 }, default(PadState).Ps4());
        var r = new PadState(PadState.A | PadState.Up | PadState.Right | PadState.Guide | PadState.Touch, 255, 0, 32767, 32767, -32767, -32767).Ps4();
        Assert.Equal(255, r[0]); Assert.True(r[1] <= 1); Assert.True(r[2] <= 1); Assert.Equal(255, r[3]); // up is 0 there
        Assert.Equal(0x1 | 0x20 | 0x400, BitConverter.ToUInt16(r, 4));
        Assert.Equal(3, r[6]);
        Assert.Equal((255, 0), (r[7], r[8]));
    }
}
