using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class CallSoundStepTests
{
    static PhoneCallView Phone(bool bt = true, bool linked = false, bool sound = false, bool paired = true) => new(true, bt, true, paired, linked, sound, "Sam's phone");

    [Fact] public void An_older_phone_app_says_nothing_and_changes_nothing()
    {
        foreach (var s in Enum.GetValues<CallSoundStep>()) Assert.Equal(s, CallSound.Settle(s, PhoneCallView.Unknown));
    }

    [Theory]
    // Windows goes on offering the line after the phone has gone: a no from the phone counts. A yes doesn't: Windows may have no line for it
    [InlineData(CallSoundStep.Waiting, true, true, CallSoundStep.Waiting)]
    [InlineData(CallSoundStep.Waiting, true, false, CallSoundStep.Waiting)]
    [InlineData(CallSoundStep.Ready, true, true, CallSoundStep.Ready)]
    [InlineData(CallSoundStep.Ready, true, false, CallSoundStep.Waiting)]
    // only the phone can say its own Bluetooth is off
    [InlineData(CallSoundStep.Waiting, false, false, CallSoundStep.PhoneBluetoothOff)]
    [InlineData(CallSoundStep.NotPaired, false, false, CallSoundStep.PhoneBluetoothOff)]
    // what's wrong on the laptop stays what's wrong, whatever the phone says
    [InlineData(CallSoundStep.LaptopBluetoothOff, false, false, CallSoundStep.LaptopBluetoothOff)]
    [InlineData(CallSoundStep.TakenByOther, true, true, CallSoundStep.TakenByOther)]
    [InlineData(CallSoundStep.Off, true, true, CallSoundStep.Off)]
    public void Both_sides_together(CallSoundStep laptop, bool phoneBluetooth, bool phoneLinked, CallSoundStep expected) =>
        Assert.Equal(expected, CallSound.Settle(laptop, Phone(phoneBluetooth, phoneLinked)));

    [Fact] public void A_phone_that_cant_tell_doesnt_get_to_say_no()
    {
        var mayNotLook = new PhoneCallView(true, true, Allowed: false, Paired: false, Linked: false, Sound: false, "Sam's phone");
        Assert.Null(mayNotLook.HandsFree);
        Assert.Equal(CallSoundStep.Ready, CallSound.Settle(CallSoundStep.Ready, mayNotLook));
        Assert.Equal(CallSoundStep.Ready, CallSound.Settle(CallSoundStep.Ready, Phone(paired: false))); // it doesn't recognise this laptop
        Assert.Null(PhoneCallView.Unknown.HandsFree);
        Assert.True(Phone(linked: true).HandsFree);
        Assert.False(Phone(linked: false).HandsFree);
    }

    [Fact] public void Reads_what_the_phone_sends()
    {
        var v = PhoneCallView.Parse(JsonNode.Parse("{\"t\":\"call_sound\",\"bt\":true,\"allowed\":true,\"paired\":true,\"linked\":true,\"sound\":false,\"name\":\"Pixel 9\"}")!.AsObject());
        Assert.Equal(new PhoneCallView(true, true, true, true, true, false, "Pixel 9"), v);
        var odd = PhoneCallView.Parse(JsonNode.Parse("{\"bt\":\"yes\",\"linked\":1,\"name\":\"" + new string('x', 500) + "\"}")!.AsObject());
        Assert.False(odd.Bluetooth); Assert.False(odd.Linked); Assert.Equal(100, odd.Name.Length);
    }
}

public class CallSoundAnswerTests
{
    /// <summary>Presses Answer twice; the other end of the pipe says how each request for it went.</summary>
    static async Task<(bool[] Worked, int Asked)> PressTwice(Func<int, bool> goes)
    {
        var (a, b) = await CallPipeTests.PairAsync();
        using var pa = a; using var pb = b;
        using var helper = new CallPipe(b);
        int asked = 0;
        _ = helper.ReadAsync(async o =>
        {
            if (o["do"]?.ToString() != "answer") return;
            bool ok = goes(++asked);
            await Task.Delay(200); // (Windows takes a moment)
            helper.Send(new JsonObject { ["is"] = "answered", ["ok"] = ok });
        });
        var sound = new CallSound();
        _ = sound.TalkAsync(a);
        var worked = await Task.WhenAll(sound.AnswerAsync(), sound.AnswerAsync());
        return (worked, asked);
    }

    [Fact] public async Task Pressed_twice_the_phone_app_is_never_asked_when_windows_answers()
    {
        var (worked, asked) = await PressTwice(nth => nth == 1); // (there's nothing left to answer the second time)
        Assert.Equal(new[] { true, true }, worked);
        Assert.Equal(1, asked);
    }

    [Fact] public async Task Pressed_twice_the_phone_app_is_asked_once_when_windows_cant_answer()
    {
        var (worked, _) = await PressTwice(_ => false);
        Assert.Single(worked, w => !w);
    }
}

public class CallSoundWordsTests
{
    [Fact] public void Every_step_says_something_and_names_the_phone_where_it_matters()
    {
        foreach (var s in Enum.GetValues<CallSoundStep>())
        {
            var (text, button, act) = CallSoundWords.For(s, "Sam's phone", "LAPTOP", "Some reason.");
            Assert.True(text.Length > 5, s.ToString());
            Assert.Equal(button.Length == 0, act == CallSoundAct.None); // a button always does something
            Assert.DoesNotContain("{", text);
        }
        Assert.Contains("Sam's phone", CallSoundWords.For(CallSoundStep.NotPaired, "Sam's phone", "LAPTOP").Text);
        Assert.StartsWith("Your phone isn't paired", CallSoundWords.For(CallSoundStep.NotPaired, "", "LAPTOP").Text);
        Assert.Contains("LAPTOP", CallSoundWords.For(CallSoundStep.Waiting, "", "LAPTOP").Text);
    }

    [Fact] public void Names_who_holds_the_calls_when_its_known()
    {
        Assert.StartsWith("Microsoft Phone Link has", CallSoundWords.For(CallSoundStep.TakenByOther, "", "L", blocker: "Microsoft Phone Link").Text);
        Assert.StartsWith("Another app has", CallSoundWords.For(CallSoundStep.TakenByOther, "", "L").Text);
    }

    /// <summary>
    /// The phone hasn't said its Bluetooth name, and Windows knows one phone, called something else: last year's,
    /// or this one. Nyx waited for the old one and said the new one's name, so nobody could see what was wrong.
    /// </summary>
    [Fact] public void A_guess_is_said_as_one_and_names_the_phone_windows_knows()
    {
        var (text, _, act) = CallSoundWords.For(CallSoundStep.Waiting, "Sam's phone", "DESK", guess: "Old phone");
        Assert.StartsWith("Waiting for Old phone", text);
        Assert.Contains("pair Sam's phone", text);
        Assert.Contains("DESK", text); // it may be the right one after all
        Assert.Equal(CallSoundAct.BluetoothSettings, act);

        foreach (var s in new[] { CallSoundStep.TakenByOther, CallSoundStep.NotTaken, CallSoundStep.Deaf })
        {
            Assert.Contains("Old phone", CallSoundWords.For(s, "Sam's phone", "DESK", guess: "Old phone").Text);
            Assert.DoesNotContain("Sam's phone", CallSoundWords.For(s, "Sam's phone", "DESK", guess: "Old phone").Text);
        }
        // that its Bluetooth is off, only the phone itself can say
        Assert.StartsWith("Bluetooth is off on Sam's phone", CallSoundWords.For(CallSoundStep.PhoneBluetoothOff, "Sam's phone", "DESK", guess: "Old phone").Text);
    }

    [Fact] public void What_the_helper_guessed_reaches_the_words()
    {
        var c = new CallSound();
        c.On(JsonNode.Parse("{\"is\":\"step\",\"step\":\"Waiting\",\"note\":\"\",\"guess\":\"Old phone\"}")!.AsObject());
        Assert.Equal(CallSoundStep.Waiting, c.Step); Assert.Equal("Old phone", c.Guess);
        c.On(JsonNode.Parse("{\"is\":\"step\",\"step\":\"Waiting\",\"note\":\"long\",\"guess\":\"\"}")!.AsObject());
        Assert.Equal("", c.Guess); Assert.Equal("long", c.Note);
    }

    [Fact] public void Only_after_many_tries_does_it_blame_the_bluetooth()
    {
        Assert.DoesNotContain("adapter", CallSoundWords.For(CallSoundStep.Waiting, "", "L").Text);
        Assert.Contains("USB Bluetooth adapter", CallSoundWords.For(CallSoundStep.Waiting, "", "L", "long").Text);
    }

    [Fact] public void Windows_10_cant_move_a_call_so_it_isnt_promised()
    {
        Assert.Contains("Sound here", CallSoundWords.For(CallSoundStep.Ready, "", "L", canMove: true).Text);
        Assert.DoesNotContain("Sound here", CallSoundWords.For(CallSoundStep.Ready, "", "L", canMove: false).Text);
    }

    [Theory]
    [InlineData(0.08f, false, "8%")]
    [InlineData(0.9f, true, "switched off")]
    public void A_mic_that_would_leave_them_guessing_is_said(float level, bool muted, string part) => Assert.Contains(part, CallSoundWords.MicNote(level, muted));

    [Theory] [InlineData(0.35f)] [InlineData(1f)] [InlineData(null)]
    public void A_good_mic_isnt(float? level) => Assert.Equal("", CallSoundWords.MicNote(level, false));

    [Fact]
    public void Sound_that_didnt_move_says_where_it_is_and_what_helps()
    {
        var seen = CallSoundWords.DidntMove(toLaptop: true, seen: true, "DESK");
        Assert.Contains("on your phone", seen.Title);
        Assert.Contains("pick DESK", seen.Body);

        // Windows never noticed this call: the phone's own screen can't send it over either
        var unseen = CallSoundWords.DidntMove(toLaptop: true, seen: false, "DESK");
        Assert.DoesNotContain("DESK", unseen.Body);
        Assert.Contains("Restarting this laptop's Bluetooth", unseen.Body); // (there's a button for it)
        foreach (var body in new[] { seen.Body, unseen.Body }) Assert.InRange(body.Length, 1, 96); // the pop-up shows two lines

        Assert.Contains("on this laptop", CallSoundWords.DidntMove(toLaptop: false, seen: true, "DESK").Title);
        Assert.Equal(CallSoundAct.RestartBluetooth, CallSoundWords.For(CallSoundStep.Deaf, "Sam's phone", "DESK").Act); // and it stays said
    }
}

public class CallIdentityTests
{
    [Fact] public void The_manifest_asks_for_calls_and_points_outside_itself()
    {
        var x = XDocument.Parse(CallIdentity.Manifest("Nyx & co.exe"));
        XNamespace f = "http://schemas.microsoft.com/appx/manifest/foundation/windows10", r = f.NamespaceName + "/restrictedcapabilities", u10 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10",
                   u13 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/13";
        Assert.Equal(CallIdentity.Name, x.Root!.Element(f + "Identity")!.Attribute("Name")!.Value);
        Assert.Equal(CallIdentity.Publisher, x.Root.Element(f + "Identity")!.Attribute("Publisher")!.Value); // must match the certificate's name
        Assert.Equal("true", x.Root.Element(f + "Properties")!.Element(u10 + "AllowExternalContent")!.Value);
        Assert.Contains("phoneLineTransportManagement", x.Descendants(r + "Capability").Select(c => c.Attribute("Name")!.Value));
        var app = x.Descendants(f + "Application").Single();
        Assert.Equal("Nyx & co.exe", app.Attribute("Executable")!.Value);
        Assert.Equal("windows.phoneCallActivation", app.Descendants(u13 + "Extension").Single().Attribute("Category")!.Value);
    }

    /// <summary>Makes and signs the real package (no admin, and nothing is trusted or installed).</summary>
    [Fact] public void Windows_makes_and_signs_the_package()
    {
        string file = Path.Combine(Path.GetTempPath(), "nyx-test-" + Guid.NewGuid().ToString("N") + ".msix");
        try
        {
            CallIdentity.Make(file, "Nyx.exe");
            using (var cert = CallIdentity.Sign(file))
            {
                Assert.Equal(CallIdentity.Publisher, cert.Subject);
                Assert.False(cert.HasPrivateKey); // only the public half comes back
            }
            using var zip = ZipFile.OpenRead(file);
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
            Assert.Contains("AppxManifest.xml", names);
            Assert.Contains("AppxSignature.p7x", names);
            Assert.Contains("Assets/StoreLogo.png", names);
            Assert.DoesNotContain(names, n => n.EndsWith(".exe") || n.EndsWith(".dll")); // no program in it
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(@"C:\Users\Sam\AppData\Local\Programs\Nyx", @"c:\users\sam\appdata\local\programs\nyx\", true)]
    [InlineData(@"C:\Nyx", @"C:\Nyx2", false)]
    [InlineData(null, @"C:\Nyx", false)]
    [InlineData("", "", false)]
    public void Belongs_to_the_nyx_in_that_folder(string? a, string? b, bool same) => Assert.Equal(same, CallIdentity.SameFolder(a, b));

    [Fact] public void Says_why_in_words_when_windows_refuses()
    {
        Assert.Contains("Microsoft Store", CallIdentity.Explain(unchecked((int)0x80073CFF), null));
        Assert.Equal("Windows said no (0x80073CF6): it failed", CallIdentity.Explain(unchecked((int)0x80073CF6), "it failed\r\nand more"));
    }
}
