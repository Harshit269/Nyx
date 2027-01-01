using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>A call's sound over the cable or Wi-Fi, against a pretend phone. (No real sound device is touched.)</summary>
public class CallWireTests
{
    static byte[] Bytes(int n) => Enumerable.Range(0, n).Select(i => (byte)i).ToArray();
    static byte[] Shorts(params int[] v) => v.SelectMany(x => BitConverter.GetBytes((short)x)).ToArray();

    /// <summary>The phone's tests expect the very same (CallWireTest.kt): each side is checked without the other.</summary>
    [Fact]
    public void Both_sides_work_out_the_same()
    {
        Assert.Equal("KdUgpJrl71tfaCks6rmXkUFnyKHf+aEEsgVXzfGXD/I=", CallWire.HelperKey(Bytes(32)));
        Assert.Equal("AAAAIAAAAAAAAAAAAAAAARTUvPgWA7A1oflNzVdE5QXhnesN", Convert.ToBase64String(CallWire.Packet(Bytes(32), 1, new byte[] { 1, 2, 3, 4 })));
    }

    [Fact]
    public void The_delay_a_hiccup_leaves_is_worked_off_between_words()
    {
        var c = new CallCushion();
        byte[] word = Shorts(3000, -3000), pause = Shorts(20, -20);
        Assert.True(c.Plays(CallCushion.Good, pause)); // as it should be
        Assert.True(c.Plays(150, word)); // late, but nothing they say is lost for that
        Assert.False(c.Plays(150, pause));
        Assert.False(c.Plays(CallCushion.Most + 20, word)); // much too late: down to what's good at once
        Assert.False(c.Plays(100, word));
        Assert.True(c.Plays(CallCushion.Good, word));
        Assert.True(c.Plays(100, word));
    }

    [Fact]
    public void One_ear_into_two_and_two_into_one()
    {
        Assert.Equal(Shorts(100, 100, -7, -7), CallWire.Stereo(Shorts(100, -7), 1));
        Assert.Equal(Shorts(50, 50, -16384, -16384), CallWire.Stereo(Shorts(100, -32768), 0.5f));
        Assert.Equal(Shorts(150, -200, 32767), CallWire.Mono(Shorts(100, 200, -100, -300, 32767, 32767)));
        Assert.Equal(32768, CallWire.Loudest(Shorts(5, -32768, 100)));
        Assert.Equal(0, CallWire.Loudest(new byte[8]));
    }

    // ------------------------------------------------------------------ a whole call

    sealed class Speaker : CallSpeaker
    {
        public readonly BlockingCollection<byte[]> Heard = new();
        public override void Play(byte[] pcm) => Heard.Add(pcm);
        public byte[] Next() => Heard.TryTake(out var pcm, 5000) ? pcm : throw new TimeoutException("nothing was played");
    }

    sealed class Mic(bool refused = false) : CallMic
    {
        public override byte[] Next() { Thread.Sleep(5); Refused = refused; return refused ? new byte[4] : Shorts(1234, -1234); }
    }

    /// <summary>What Nyx on the phone does: a door for one call, their voice out of it and yours into it.</summary>
    sealed class Phone : IDisposable
    {
        public readonly CallWire Wire;
        public readonly Speaker Speaker = new();
        public readonly BlockingCollection<(string Why, bool Heard)> Ended = new();
        readonly BlockingCollection<JsonObject> _told = new();
        readonly TcpListener _door = new(IPAddress.Loopback, 0);
        byte[] _key = Array.Empty<byte>(), _micKey = Array.Empty<byte>();
        TcpClient? _laptop;
        long _count, _last;

        public int Id { get; private set; }

        public Phone(bool micRefused = false)
        {
            _door.Start();
            Wire = new CallWire(o => { _told.Add(o); return Task.CompletedTask; }, p => Task.FromResult<CallDoor?>(new CallDoor("127.0.0.1", p)), () => Speaker, () => new Mic(micRefused));
            Wire.Ended += (why, heard) => Ended.Add((why, heard));
        }

        public JsonObject Told() => _told.TryTake(out var o, 5000) ? o : throw new TimeoutException("the laptop said nothing");
        public bool ToldMore => _told.Count > 0;

        public void Says(string what, params (string, JsonNode?)[] more)
        {
            var o = new JsonObject { ["t"] = what, ["id"] = Id };
            foreach (var (k, v) in more) o[k] = v;
            Wire.Said(what, JsonNode.Parse(o.ToJsonString())!.AsObject());
        }

        /// <summary>The laptop asks for the sound and comes to the door.</summary>
        public Phone Called(CallWay way = CallWay.Music, bool sure = false)
        {
            Wire.Begin(way, sure);
            var o = Told();
            Assert.Equal("call_wire", o["t"]!.ToString());
            Assert.Equal((int)way, (int)o["way"]!); Assert.Equal(sure, (bool)o["sure"]!);
            Id = (int)o["id"]!; _key = Convert.FromBase64String(o["key"]!.ToString()); _micKey = Convert.FromBase64String(o["mic"]!.ToString());
            Assert.Equal(32, _key.Length); Assert.Equal(32, _micKey.Length); Assert.NotEqual(_key, _micKey);
            Says("call_wire_ready", ("port", ((IPEndPoint)_door.LocalEndpoint).Port));
            _laptop = _door.AcceptTcpClient();
            _laptop.ReceiveTimeout = 5000;
            return this;
        }

        public void Speaks(params int[] pcm) => Sends(CallWire.Packet(_key, ++_count, Shorts(pcm)));
        public void Closes() => _laptop!.Close();
        public void Sends(byte[] packet) => _laptop!.GetStream().Write(packet);
        public byte[] Again() => CallWire.Packet(_key, _count, Shorts(9));

        /// <summary>The next piece of the laptop's mic, opened as the phone does it.</summary>
        public byte[] Hears()
        {
            var net = _laptop!.GetStream();
            var size = new byte[4];
            net.ReadExactly(size);
            var packet = new byte[BinaryPrimitives.ReadInt32BigEndian(size)];
            net.ReadExactly(packet);
            long n = BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(4));
            Assert.Equal(_last + 1, n); _last = n;
            var pcm = new byte[packet.Length - 28];
            using var gcm = new AesGcm(_micKey, 16);
            gcm.Decrypt(packet.AsSpan(0, 12), packet.AsSpan(12, pcm.Length), packet.AsSpan(packet.Length - 16), pcm);
            return pcm;
        }

        public (string Why, bool Heard) Over() => Ended.TryTake(out var e, 5000) ? e : throw new TimeoutException("it went on");
        public void Dispose() { Wire.End(); _laptop?.Dispose(); _door.Stop(); }
    }

    static void Until(Func<bool> yes) => Assert.True(SpinWait.SpinUntil(yes, 5000));

    [Fact]
    public void You_hear_them_and_they_hear_you()
    {
        using var phone = new Phone().Called();
        Assert.True(phone.Wire.On); Assert.False(phone.Wire.Here); // asked for, but nobody has been heard yet
        phone.Speaks(1, 2, 3);
        Assert.Equal(Shorts(1, 2, 3), phone.Speaker.Next());
        Assert.True(phone.Wire.Here);
        phone.Speaks(4);
        Assert.Equal(Shorts(4), phone.Speaker.Next());
        for (int i = 0; i < 3; i++) Assert.Equal(Shorts(1234, -1234), phone.Hears());
    }

    /// <summary>It never falls quiet altogether: three seconds without a word and the phone takes the call back.</summary>
    [Fact]
    public void With_your_mic_off_only_silence_goes_out()
    {
        using var phone = new Phone().Called();
        phone.Wire.Muted = true;
        Until(() => phone.Hears().All(b => b == 0));
        for (int i = 0; i < 3; i++) Assert.Equal(new byte[4], phone.Hears());
        phone.Wire.Muted = false;
        Until(() => phone.Hears().Any(b => b != 0));
    }

    /// <summary>The phone's own mic may be in the call as well, or instead: only the phone can switch that off.</summary>
    [Fact]
    public void Your_mic_off_is_told_to_the_phone_too()
    {
        using var phone = new Phone().Called();
        void Told(bool off)
        {
            var o = phone.Told();
            Assert.Equal("call_wire_mute", o["t"]!.ToString()); Assert.Equal(off, (bool)o["off"]!); Assert.Equal(phone.Id, (int)o["id"]!);
        }
        phone.Says("call_wire_note", ("is", "begun"));
        Assert.False(phone.ToldMore); // it's on: nothing to say
        phone.Wire.Muted = true;
        Told(true);
        phone.Says("call_wire_note", ("is", "begun")); // the phone's side was only now ready for it
        Told(true);
        phone.Wire.Muted = false;
        Told(false);
    }

    [Fact]
    public void Windows_keeping_the_mic_doesnt_end_the_call_but_is_noticed()
    {
        using var phone = new Phone(micRefused: true).Called();
        Assert.Equal(new byte[4], phone.Hears());
        Until(() => phone.Wire.MicRefused);
        phone.Speaks(1);
        Assert.Equal(Shorts(1), phone.Speaker.Next()); // them you still hear
        using var fine = new Phone().Called();
        fine.Hears();
        Assert.False(fine.Wire.MicRefused);
    }

    [Fact]
    public void Your_mic_stays_off_when_the_sound_comes_back_after_a_hiccup_but_not_for_the_next_call()
    {
        using var phone = new Phone().Called();
        phone.Wire.Muted = true;
        phone.Says("call_wire_end", ("why", "lost"));
        phone.Over();
        Assert.True(phone.Wire.Muted);
        phone.Wire.Over();
        Assert.False(phone.Wire.Muted);
    }

    [Fact]
    public void To_phone_ends_it_on_both_sides()
    {
        using var phone = new Phone().Called();
        phone.Wire.End();
        Assert.False(phone.Wire.On);
        var o = phone.Told();
        Assert.Equal("call_wire_stop", o["t"]!.ToString()); Assert.Equal(phone.Id, (int)o["id"]!);
        Assert.Equal(("laptop", false), phone.Over());
        Assert.ThrowsAny<IOException>(() => { for (int i = 0; i < 1000; i++) phone.Hears(); }); // and the way is closed
    }

    [Fact]
    public void The_phone_can_take_it_back_too()
    {
        using var phone = new Phone().Called();
        phone.Speaks(1);
        phone.Speaker.Next();
        phone.Says("call_wire_end", ("why", "phone"));
        Assert.Equal(("phone", true), phone.Over());
        Assert.False(phone.Wire.On); Assert.False(phone.Wire.Here);
        Assert.False(phone.ToldMore); // it knows
    }

    /// <summary>As it really goes: the sound's line closes first, and why comes a moment later through the other one.</summary>
    [Fact]
    public void Why_the_phone_took_it_back_counts_though_the_line_is_closed_by_then()
    {
        using var phone = new Phone().Called();
        phone.Speaks(1);
        phone.Speaker.Next();
        phone.Closes();
        Thread.Sleep(150);
        phone.Says("call_wire_end", ("why", "phone"));
        Assert.Equal(("phone", true), phone.Over()); // not "lost": Nyx would take the call back to the laptop
        Assert.False(phone.ToldMore);
    }

    [Fact]
    public void A_line_that_closes_without_a_word_is_lost()
    {
        using var phone = new Phone().Called();
        phone.Speaks(1);
        phone.Speaker.Next();
        phone.Closes();
        Assert.Equal(("lost", true), phone.Over());
        Assert.Equal("call_wire_stop", phone.Told()["t"]!.ToString());
    }

    [Fact]
    public void What_isnt_the_phones_own_is_never_played()
    {
        foreach (var bad in new Func<Phone, byte[]>[]
        {
            p => p.Again(), // sent twice
            p => CallWire.Packet(Bytes(32), 50, Shorts(9)), // under another key
            _ => new byte[] { 0x7f, 0xff, 0xff, 0xff },
        })
        {
            using var phone = new Phone().Called();
            phone.Speaks(1);
            Assert.Equal(Shorts(1), phone.Speaker.Next());
            phone.Sends(bad(phone));
            Assert.Equal(("lost", true), phone.Over());
            Assert.Empty(phone.Speaker.Heard);
        }
    }

    [Fact]
    public void A_phone_that_isnt_reachable_ends_it()
    {
        using var phone = new Phone();
        var wire = new CallWire(_ => Task.CompletedTask, _ => Task.FromResult<CallDoor?>(null), () => new Speaker(), () => new Mic());
        var ended = new BlockingCollection<string>();
        wire.Ended += (why, _) => ended.Add(why);
        int id = 0;
        var asks = new CallWire(o => { if (o["t"]!.ToString() == "call_wire") id = (int)o["id"]!; return Task.CompletedTask; }, _ => Task.FromResult<CallDoor?>(null), () => new Speaker(), () => new Mic());
        asks.Ended += (why, _) => ended.Add(why);
        asks.Begin(CallWay.Music, false);
        asks.Said("call_wire_ready", new JsonObject { ["id"] = id, ["port"] = 4711 });
        Assert.True(ended.TryTake(out var said, 5000));
        Assert.Equal("unreachable", said);
        Assert.False(asks.On);
    }

    [Fact]
    public void A_word_about_an_earlier_call_changes_nothing()
    {
        using var phone = new Phone().Called();
        foreach (var what in new[] { "call_wire_end", "call_wire_ready", "call_wire_note" })
            phone.Wire.Said(what, new JsonObject { ["id"] = phone.Id ^ 1, ["why"] = "over", ["port"] = 1, ["is"] = "way", ["way"] = 3 });
        phone.Speaks(5);
        Assert.Equal(Shorts(5), phone.Speaker.Next());
        Assert.Equal(CallWay.Music, phone.Wire.Way); Assert.False(phone.Wire.Talking);
    }

    [Fact]
    public void They_cant_hear_you_so_the_next_way_is_tried_down_to_the_phones_own_mic()
    {
        using var phone = new Phone().Called();
        phone.Says("call_wire_note", ("is", "way"), ("way", 0));
        Assert.True(phone.Wire.Talking);
        foreach (var way in new[] { CallWay.MusicMicOn, CallWay.Assistant, CallWay.Voice, CallWay.PhoneMic, CallWay.Music })
        {
            Assert.Equal(way, phone.Wire.NextWay());
            Assert.False(phone.Wire.Talking); // until the phone says it has it
            var o = phone.Told();
            Assert.Equal("call_wire_way", o["t"]!.ToString()); Assert.Equal((int)way, (int)o["way"]!); Assert.Equal(phone.Id, (int)o["id"]!);
            phone.Says("call_wire_note", ("is", "way"), ("way", (int)way));
            Assert.Equal(way, phone.Wire.Way);
        }
    }

    [Fact]
    public void The_phone_may_pick_another_way_itself()
    {
        using var phone = new Phone().Called(CallWay.Music);
        phone.Says("call_wire_note", ("is", "refused"), ("way", 0), ("what", "Pal Stream Open Error"));
        phone.Says("call_wire_note", ("is", "way"), ("way", 2));
        Assert.Equal(CallWay.Assistant, phone.Wire.Way); Assert.True(phone.Wire.Talking);
        phone.Says("call_wire_note", ("is", "way"), ("way", 99)); // (a newer phone's: not known here)
        Assert.Equal(CallWay.Assistant, phone.Wire.Way);
    }

    // ------------------------------------------------------------------ which way, and the words

    static PhoneCallView View(bool can = true, bool helper = false, bool net = true, bool linked = false) => new(true, true, true, true, linked, false, "Sam's phone", can, helper, net);

    [Theory]
    [InlineData(CallSoundStep.Off, true, true, true, CallSoundStep.Ready)]
    [InlineData(CallSoundStep.Off, true, false, true, CallSoundStep.PlugIn)]
    [InlineData(CallSoundStep.Waiting, true, false, true, CallSoundStep.PlugIn)] // Bluetooth doesn't get there: the cable once does more than waiting
    [InlineData(CallSoundStep.Ready, true, false, true, CallSoundStep.Ready)] // Bluetooth works meanwhile
    [InlineData(CallSoundStep.Off, true, true, false, CallSoundStep.NoNetwork)] // the link itself is over Bluetooth
    [InlineData(CallSoundStep.Waiting, false, false, true, CallSoundStep.Waiting)] // an older phone, or an older Nyx on it
    [InlineData(CallSoundStep.NeedsSetup, false, false, true, CallSoundStep.NeedsSetup)]
    [InlineData(CallSoundStep.Deaf, true, false, true, CallSoundStep.Deaf)] // Windows needs its Bluetooth restarted, and there's a button for that
    [InlineData(CallSoundStep.Deaf, true, true, true, CallSoundStep.Ready)]
    public void The_way_without_bluetooth_comes_first(CallSoundStep bluetooth, bool can, bool helper, bool net, CallSoundStep expected)
    {
        Assert.Equal(expected, CallSound.Choose(bluetooth, View(can, helper, net), wire: true));
        Assert.Equal(bluetooth, CallSound.Choose(bluetooth, View(can, helper, net), wire: false)); // you picked Bluetooth
    }

    [Fact]
    public void Without_a_link_it_says_so()
    {
        Assert.Equal(CallSoundStep.Unlinked, CallSound.Choose(CallSoundStep.Off, PhoneCallView.Unknown, wire: true));
        Assert.Equal(CallSoundStep.Unlinked, CallSound.Choose(CallSoundStep.NeedsSetup, PhoneCallView.Unknown, wire: true)); // (it may turn out that it isn't needed)
        Assert.Equal(CallSoundStep.Waiting, CallSound.Choose(CallSoundStep.Waiting, PhoneCallView.Unknown, wire: true));
    }

    [Fact]
    public void Reads_what_the_phone_says_about_it()
    {
        var v = PhoneCallView.Parse(JsonNode.Parse("{\"bt\":false,\"wireCan\":true,\"wire\":true,\"sound\":true,\"name\":\"Sam's phone\"}")!.AsObject());
        Assert.True(v.WireCan); Assert.True(v.Wire); Assert.True(v.ByWire); Assert.False(v.Bluetooth);
        Assert.False((v with { Net = false }).ByWire);
        var old = PhoneCallView.Parse(JsonNode.Parse("{\"bt\":true}")!.AsObject());
        Assert.False(old.WireCan); Assert.False(old.Wire);
    }

    [Fact]
    public void Each_reason_for_waiting_has_words_and_the_right_button()
    {
        (string Text, string Button, CallSoundAct Act) Says(string note) => CallSoundWords.For(CallSoundStep.PlugIn, "Sam's phone", "DESK", note);
        Assert.Contains("Plug Sam's phone in", Says("").Text); Assert.Equal(CallSoundAct.None, Says("").Act);
        Assert.Contains("tap Allow", Says("allow").Text);
        Assert.Equal(CallSoundAct.MirrorPage, Says("adb").Act);
        Assert.Equal(CallSoundAct.Helper, Says("failed").Act);
        Assert.Contains("Plug the phone in", CallSoundWords.WireEnded("helper", heard: false).Body);
        Assert.Contains("Use Bluetooth", CallSoundWords.WireEnded("trouble", heard: false).Body); // the cable wouldn't help there
        var ready = CallSoundWords.For(CallSoundStep.Ready, "Sam's phone", "DESK", uses: "Some Headset", wire: true).Text;
        Assert.Contains("Some Headset", ready); Assert.Contains("Bluetooth can stay off", ready);
    }
}
