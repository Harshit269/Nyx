using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class PopSourceTests
{
    static NotifItem N(string app, string title, string pkg = "", bool conversation = false, string id = "0|x") =>
        new() { Id = id, App = app, Pkg = pkg, Title = title, Conversation = conversation };

    [Fact] public void A_chat_app_has_a_person()
    {
        var s = PopSource.Of(N("WhatsApp", "Sam", "com.whatsapp"));
        Assert.Equal(("com.whatsapp", "Sam", "app:com.whatsapp", "chat:com.whatsapp|sam"), (s.Pkg, s.Chat, s.AppKey, s.Key));
    }
    [Fact] public void Another_app_has_none() => Assert.Equal("app:com.news", PopSource.Of(N("News", "Breaking: something", "com.news")).Key);
    [Fact] public void The_phone_can_say_its_a_conversation() => Assert.Equal("Ana", PopSource.Of(N("SomeChat", "Ana", "com.some.chat", conversation: true)).Chat);
    [Fact] public void The_apps_own_notice_isnt_a_person() => Assert.Equal("", PopSource.Of(N("WhatsApp", "WhatsApp", "com.whatsapp")).Chat);

    [Theory]
    [InlineData("Family (3 messages)", "Family")]
    [InlineData("Family (12 new messages)", "Family")]
    [InlineData("\u200eSam\u200f", "Sam")]
    [InlineData("  Sam ", "Sam")]
    [InlineData("Party (Goa)", "Party (Goa)")]     // a real name in brackets stays
    [InlineData("Class of 2019", "Class of 2019")]
    public void Counts_and_invisible_marks_dont_make_another_chat(string title, string name) => Assert.Equal(name, PopSource.ChatName(title));

    [Theory]
    [InlineData("Messages", "com.google.android.apps.messaging")]
    [InlineData("Messages", "com.samsung.android.messaging")]
    [InlineData("SMS", "com.unknown.sms")]
    public void Every_texting_app_is_texts(string app, string pkg)
    {
        Assert.Equal(PopSource.Texts, PopSource.Of(N(app, "Sam", pkg)).Pkg);
        Assert.Equal(PopSource.Text("Sam").Key, PopSource.Of(N(app, "Sam", pkg)).Key); // a text and its notification are the same person
        Assert.Equal("app:sms", PopSource.ForApp(pkg, app).AppKey);
    }

    [Fact] public void An_iphone_app_goes_by_name() => Assert.Equal("app:ios:swiggy", PopSource.Of(N("Swiggy", "Your order", id: "ios:7")).Key);
}

public class QuietListTests
{
    static readonly DateTime Now = new(2026, 12, 22, 15, 0, 0, DateTimeKind.Utc);
    static readonly PopSource Sam = new("com.whatsapp", "WhatsApp", "Sam"), Ana = new("com.whatsapp", "WhatsApp", "Ana"), News = new("com.news", "News", "");

    [Fact] public void Nothing_is_quiet_to_start_with() => Assert.Null(new QuietList().Holds(Sam, Now));
    [Fact] public void One_person_only()
    {
        var q = new QuietList(); q.SetChat(Sam, null);
        Assert.NotNull(q.Holds(Sam, Now)); Assert.Null(q.Holds(Ana, Now)); Assert.Null(q.Holds(News, Now));
    }
    [Fact] public void The_whole_app()
    {
        var q = new QuietList(); q.SetApp(Sam, null);
        Assert.NotNull(q.Holds(Sam, Now)); Assert.NotNull(q.Holds(Ana, Now)); Assert.Null(q.Holds(News, Now));
    }
    [Fact] public void It_ends_by_itself()
    {
        var q = new QuietList(); q.SetChat(Sam, Now.AddHours(1));
        Assert.NotNull(q.Holds(Sam, Now.AddMinutes(59)));
        Assert.Null(q.Holds(Sam, Now.AddMinutes(61)));
        Assert.False(q.Prune(Now)); Assert.True(q.Prune(Now.AddHours(2))); Assert.Empty(q.Chats(Now));
    }
    [Fact] public void Another_name_in_capitals_is_the_same_person()
    {
        var q = new QuietList(); q.SetChat(Sam, null);
        Assert.NotNull(q.Holds(Sam with { Chat = "SAM" }, Now));
    }
    [Fact] public void It_survives_a_restart()
    {
        var q = new QuietList(); q.SetChat(Sam, Now.AddHours(8)); q.SetApp(News, null);
        var again = QuietList.Parse(q.Save());
        Assert.Equal(("Sam", "WhatsApp", (DateTime?)Now.AddHours(8)), (again.Chats(Now)[0].Name, again.Chats(Now)[0].App, again.Chats(Now)[0].Until));
        Assert.Equal(1, again.AppCount(Now)); Assert.Null(again.Holds(News, Now)!.Until);
        Assert.Equal(Now.AddHours(8), again.NextEnd);
    }
    [Theory] [InlineData("")] [InlineData("not json")] [InlineData("{}")] [InlineData("[1,2,{\"k\":\"bad\"}]")] [InlineData("[{\"k\":\"chat:x|y\",\"u\":\"zz\"}]")]
    public void Damaged_settings_dont_break_it(string json) => Assert.Null(QuietList.Parse(json).Holds(Sam, Now));

    [Fact] public void Says_when_it_ends()
    {
        var local = new DateTime(2026, 12, 22, 20, 0, 0, DateTimeKind.Local);
        Assert.Equal("always quiet", QuietList.Say(null, local));
        Assert.Equal("quiet until " + local.AddHours(1).ToString("t"), QuietList.Say(local.AddHours(1).ToUniversalTime(), local));
        Assert.StartsWith("until " + local.AddHours(8).ToString("ddd"), QuietList.Until(local.AddHours(8).ToUniversalTime(), local)); // tomorrow: the day too
    }
}

public class FloodGuardTests
{
    static readonly DateTime T0 = new(2026, 12, 22, 15, 0, 0, DateTimeKind.Utc);
    static List<FloodGuard.Answer> Send(FloodGuard g, int count, double everySeconds, string key = "sam", double from = 0) =>
        Enumerable.Range(0, count).Select(i => g.Ask(key, T0.AddSeconds(from + i * everySeconds))).ToList();

    [Fact] public void A_few_quick_ones_all_show() => Assert.All(Send(new(), 5, 3), a => Assert.Equal(FloodGuard.Answer.Show, a));
    [Fact] public void An_ordinary_chat_all_shows() => Assert.All(Send(new(), 60, 50), a => Assert.Equal(FloodGuard.Answer.Show, a));

    [Fact] public void A_burst_gets_one_last_pop_up_then_waits()
    {
        var a = Send(new(), 40, 2);
        Assert.Equal(5, a.Count(x => x == FloodGuard.Answer.Show));
        Assert.Equal(1, a.Count(x => x == FloodGuard.Answer.Last));
        Assert.Equal(FloodGuard.Answer.Last, a[5]);
        Assert.Equal(34, a.Count(x => x == FloodGuard.Answer.Hold));
    }
    [Fact] public void A_steady_drip_is_held_too()
    {
        var a = Send(new(), 60, 20); // three a minute, for twenty minutes
        Assert.Equal(14, a.Count(x => x == FloodGuard.Answer.Show));
        Assert.Equal(1, a.Count(x => x == FloodGuard.Answer.Last));
    }
    [Fact] public void After_a_pause_it_pops_up_again()
    {
        var g = new FloodGuard();
        Send(g, 20, 1);
        Assert.Equal(FloodGuard.Answer.Hold, g.Ask("sam", T0.AddSeconds(60)));
        Assert.Equal(FloodGuard.Answer.Show, g.Ask("sam", T0.AddSeconds(60 + 130)));
    }
    [Fact] public void Others_arent_touched()
    {
        var g = new FloodGuard();
        Send(g, 20, 1);
        Assert.Equal(FloodGuard.Answer.Show, g.Ask("ana", T0.AddSeconds(21)));
    }
    [Fact] public void Keep_showing_means_it()
    {
        var g = new FloodGuard();
        Send(g, 20, 1);
        g.Free("sam", T0.AddHours(1));
        Assert.All(Send(g, 30, 2, from: 30), a => Assert.Equal(FloodGuard.Answer.Show, a));
        Assert.Contains(FloodGuard.Answer.Hold, Send(g, 30, 2, from: 3700)); // and an hour later it's calm again
    }
}

public class RepeatsTests
{
    static readonly DateTime T0 = new(2026, 12, 22, 15, 0, 0, DateTimeKind.Utc);
    readonly Repeats _r = new();
    int _seconds, _ids;

    // each arrives a second after the one before; true when it's a message of its own
    bool Text(string name, string body, string number = "") => !_r.Again(new SmsItem { Address = number, Body = body, Inbox = true }, name, T0.AddSeconds(_seconds++));
    bool Notif(string title, string text, string app = "Messages", string pkg = "") =>
        !_r.Again(new NotifItem { Id = "0|" + _ids++, App = app, Pkg = pkg, Title = title, Text = text }, T0.AddSeconds(_seconds++));

    [Fact] public void A_text_and_its_notification_are_one_message()
    {
        Assert.True(Text("Sam", "see you at six"));
        Assert.False(Notif("Sam", "see you at six"));
    }
    [Fact] public void Also_when_the_notification_is_first()
    {
        Assert.True(Notif("Sam", "see you at six"));
        Assert.False(Text("Sam", "see you at six"));
    }
    [Fact] public void And_when_the_two_name_the_sender_differently()
    {
        Assert.True(Text("+15550100123", "ok"));
        Assert.False(Notif("Sam", "ok", "Samsung Messages", "com.samsung.android.messaging"));
    }

    [Theory] // s: a text, n: its notification; big letters are Sam's, small ones Ana's
    [InlineData("SNsn")] [InlineData("SsNn")] [InlineData("SsnN")] [InlineData("NnSs")] [InlineData("NSsn")] [InlineData("SNns")] [InlineData("NnsS")]
    public void The_same_words_from_two_people_are_two_messages(string order) =>
        Assert.Equal(2, order.Count(c => char.ToUpper(c) == 'S' ? Text(char.IsUpper(c) ? "Sam" : "Ana", "ok") : Notif(char.IsUpper(c) ? "Sam" : "Ana", "ok")));

    [Fact] public void The_same_words_in_two_apps_are_two_messages()
    {
        Assert.True(Text("Sam", "ok"));
        Assert.True(Notif("Sam", "ok", "WhatsApp", "com.whatsapp"));
        Assert.True(Notif("Ana", "ok", "Gmail", "com.google.android.gm"));
        Assert.True(Notif("Ana", "ok", "Slack", "com.slack"));
        Assert.True(Notif("Lea", "ok", "Slack", "com.slack"));
        Assert.False(Notif("Sam", "ok")); // and this is still Sam's text
    }
    [Fact] public void Somebody_who_says_it_twice_wrote_two_texts()
    {
        Assert.True(Text("Sam", "hello?")); Assert.False(Notif("Sam", "hello?"));
        Assert.True(Text("Sam", "hello?")); Assert.False(Notif("Sam", "hello?"));
    }
    [Fact] public void An_app_that_posts_the_same_again_isnt_news()
    {
        Assert.True(Notif("Parcel", "Out for delivery", "Shop"));
        Assert.False(Notif("Parcel (2)", "Out for delivery", "Shop"));
        _seconds = 21; // counted from the first one, or an app that never stops would stay unseen
        Assert.True(Notif("Parcel", "Out for delivery", "Shop"));
    }
    [Fact] public void Later_its_a_new_message()
    {
        Assert.True(Text("Sam", "ok"));
        _seconds = 30;
        Assert.True(Notif("Sam", "ok"));
    }
    [Fact] public void Without_words_nothing_is_the_same()
    {
        Assert.True(Notif("Sam", "")); Assert.True(Notif("Sam", " ")); Assert.True(Text("Sam", ""));
    }

    [Fact] public void A_messaging_app_Nyx_doesnt_know_names_the_same_person_or_says_a_whole_sentence()
    {
        Assert.True(Text("+15550100123", "ok"));
        Assert.True(Notif("Ana", "ok", "Some Texting", "com.some.texting"));
        Assert.False(Notif("+1 555-010-0123", "ok", "Some Texting", "com.some.texting"));
        Assert.True(Text("XY-BANKXY", "Your account was credited with 500.00 today."));
        Assert.False(Notif("Bank of Somewhere", "Your account was credited with 500.00 today.", "Some Texting", "com.some.texting"));
    }
}

public class PopRulesTests
{
    [Theory]
    [InlineData(true, true, false, false, true, true)]    // an app updating its own notification
    [InlineData(false, true, false, false, true, false)]  // the first time it shows
    [InlineData(true, true, true, false, true, false)]    // a chat: a change is a new message, whatever the app says
    [InlineData(true, false, true, false, true, false)]
    [InlineData(false, false, false, true, true, true)]   // silent on the phone
    [InlineData(false, false, true, true, true, true)]    // a chat you made silent there
    [InlineData(false, false, false, true, false, false)] // ...and you want those here
    public void Quiet_when_the_phone_was(bool update, bool once, bool chat, bool silent, bool follow, bool expected) =>
        Assert.Equal(expected, PopRules.SilentThere(update, once, chat, silent, follow));

    [Fact] public void The_same_words_again_dont_pop_up_twice()
    {
        NotifItem N(string text, string full = "") => new() { Title = "Sam", Text = text, Full = full };
        Assert.False(PopRules.SameAgain(null, N("hi")));
        Assert.True(PopRules.SameAgain(N("hi"), N("hi")));
        Assert.False(PopRules.SameAgain(N("hi"), N("hi", "hi\nhi"))); // "hi" twice is a second message
    }

    [Fact] public void Says_who_is_flooding()
    {
        Assert.Equal("Sam is sending a lot", PopRules.FloodTitle(new("com.whatsapp", "WhatsApp", "Sam")));
        Assert.Equal("News keeps sending notifications", PopRules.FloodTitle(new("com.news", "News", "")));
        Assert.Contains("Messages", PopRules.FloodBody(PopSource.Text("Sam")));
    }
}
