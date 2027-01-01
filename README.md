# Nyx

Your Android phone and your Windows laptop, linked. Nyx is named after Pluto's small
moon: the laptop is the planet, the phone is its moon.

No account, no cloud. The phone and the laptop talk to each other directly, over your
own Wi-Fi (encrypted), the USB cable or Bluetooth. Current version: **1.15.0**.

| On the laptop | On the phone |
|---|---|
| Notifications from the phone: everything in the shade, cleared when it's cleared on the phone; mark as read or dismiss from either side; **pop up, quiet or off** for each app; quiet for one person or group; calm when someone floods you; quiet during full-screen games; words hidden while you stream | Lock, sleep, restart or shut down the laptop (Cancel during the 15-second countdown) |
| Texts: read, reply, start new ones, live incoming, mark all read | Wake the laptop from sleep (Wi-Fi wake-on-LAN) |
| Calls: incoming panel, answer, decline, dial, hang up | **Requests to laptop**: what you asked for and how it went, gone when nothing's pending |
| **Talk through the laptop**: a call's sound on its mic and speakers or on your headset, over Wi-Fi, the cable or Bluetooth, and back to the phone mid-call | **Use as second screen**: extend the laptop's desktop onto the phone, with real touch. Each program's sound plays where its window is, or where you choose |
| **Screen mirroring**: scrcpy over USB or Wi-Fi (up to 120 fps, with sound), or Nyx's own Wi-Fi mirror (H.264 video, sound, click to tap) | **Use as webcam** in Meet, Zoom or Teams (via OBS Virtual Camera) |
| **Phone sound on the laptop** (moves there; the phone goes quiet) | **Use as microphone** (via VB-Audio Virtual Cable) |
| Your phone's wallpaper, battery, signal and charging state | The laptop's on/off log (today or the last 7 days) |
| Find phone: ring it at full volume, even on silent | Share any file or photo to the laptop (Share > Nyx) |
| Send files to the phone: drag onto the window, Send file, or right-click > **Send to > Nyx (phone)** | Pick **Wi-Fi or the USB cable** from the link pill |
| **Shared clipboard** both ways | Share a web link to Nyx and it **opens in the laptop's browser** |
| **Right-click any link: Open link on phone** (Chrome, Vivaldi, Edge, Brave extension) | |
| **Lock when you walk away** with your phone (optional) | **Mousepad**: pointer, keyboard, media keys and slide clicker for the laptop |
| **Now playing**: the phone's music, play/pause and skip, with **lyrics** lit up as they're sung; also in Windows' media controls and media keys | **Playing on your laptop**: the laptop's music with a seek bar and **lyrics** lit up as they're sung, also in Android's media controls |
| **Photos from your phone**: every album, click a picture to open, copy, share or delete it (optional) | **Laptop screenshots**: see, save, share or delete them |
| **Ctrl + Alt + S**: select part of the screen, and your phone asks whether to share it | **Controller**: play the laptop's games, in an Xbox or PlayStation layout |
| **Your own home page**: move, resize, add and remove its widgets | Lyrics in six looks, in your own colours |
| **Dynamic island**: music, timer, clipboard, notes, calendar, apps and folders, from a bar at the top of the screen | |
| Pick **Wi-Fi or the USB cable** from the link pill (green dot when linked) | **Home you arrange yourself**: laptop status, volume, brightness, shortcuts and how busy it is |
| Starts with Windows, lives in the tray (double-click to open) | **Find laptop** (it rings, even when muted) and **Laptop files** (look in folders you choose there, save copies) |
| iPhone notifications too (beta, no iPhone app needed) | Home screen widget, Quick Settings buttons, and linking over the phone's own hotspot |

    desktop/   Windows app: C# .NET 8, WPF (Windows 10 2004+ / Windows 11)
    android/   Phone app: Kotlin, Android 8+, no third-party libraries
    tests/     Laptop test suite (xUnit)
    docs/      The website (GitHub Pages)
    browser/   The "open on phone" browser extension (built into Nyx.exe)
    design/    App icon source
    DESIGN.md  The visual system and the rules behind it
    ROADMAP.md What's next, including features on hold

## Build and run

### Laptop

1. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Try it with sample data, no phone needed:

       cd desktop
       dotnet run -- --demo

3. Optional, for developers: register your build folder as a Windows app, which adds Nyx to
   Windows' Share window. (Everybody else presses **Install** in Nyx.) Turn on Settings > System > For developers > **Developer Mode**, then

       cd desktop
       powershell -ExecutionPolicy Bypass -File .\register-package.ps1

   and open **Nyx** from the Start menu. Run the same script again to update; your
   pairing and settings are kept.
4. The first time, Windows asks whether Nyx may use the network. Allow it on
   **private** networks: this is how the phone finds the laptop on Wi-Fi.

### Phone

    cd android
    gradlew assembleDebug        (or open the android folder in Android Studio)

Install `app/build/outputs/apk/debug/app-debug.apk`. In the app, work down the
**Set up** card (it disappears once everything is allowed), then switch **Bridge** on.

Android 13+ blocks texts, call log and notification access for apps installed from a
file. If a permission is greyed out: Settings > Apps > Nyx > ⋮ > **Allow restricted
settings**, then allow it. The app's Set up card takes you there.

## Pairing

1. Phone and laptop on the same Wi-Fi, Bridge on in the phone app.
2. The laptop's Overview shows your phone under "On your Wi-Fi". Press **Pair**. (To pair another laptop later,
   first tap **Settings > Pair another laptop** on the phone: it takes requests for two minutes.)
3. Both screens show a 6-digit code. If they match, allow it on the phone.

From then on they link up by themselves whenever both are on the same Wi-Fi, and the
phone app brings the bridge back on its own after a restart or an update. Bluetooth
works too, as a fallback (pick the phone under "Paired phones" and press Connect).

## Security

Your phone can shut down your laptop and read your texts, so every link is locked to
your paired phone:

- **Pairing** uses an elliptic-curve key exchange (P-256 ECDH) with a commitment, and a
  6-digit code both screens show, so someone else on the Wi-Fi can't slip in between.
  Nothing is saved unless you confirm on both sides.
- **Every Wi-Fi connection** starts with a mutual challenge (HMAC-SHA256 over fresh
  nonces). Both sides must prove they hold the pairing secret before any message moves.
- **Every message** after that is AES-256-GCM encrypted with a key unique to the
  connection.
- **Bluetooth** links need your approval on the phone the first time ("Allow
  [your laptop] to link with Nyx?"). A laptop you deny can't ask again for 10 minutes.
- **On the laptop**, pairing secrets are sealed with Windows DPAPI for your account. On
  the phone, Nyx's data is excluded from cloud backup and device-to-device transfer.
- **The phone's door for links** is only on your Wi-Fi network, never on mobile data, and
  half-open connections are limited. A stream (mirror, webcam, sound, a call) opens a door of
  its own for a moment, sealed with a key made for that one stream.
- **Everything from the phone is checked** before use. For example, the address handed
  to scrcpy must be a plain IPv4 address, so nothing extra can reach its command line.
- The laptop keeps a short activity log (`%LOCALAPPDATA%\Nyx\nyx.log`) with events and
  reasons only: never message contents, numbers, keys or passwords.

See [SECURITY.md](SECURITY.md) to report a problem.

**What goes online.** Nyx has no server of its own. It asks GitHub for new versions (about once a day), up to six
lyrics services for a song's lyrics (while you have them open, or for each song if you switch on *Lyrics at the top* in the island) and YouTube for a video's picture (only while one plays on the phone and its app
gives none). Each can be switched off or left closed, and is sent only what it's asked for: see Updates and Now playing below.

## Wi-Fi or the USB cable

Tap the link pill (top right on the laptop, next to light/dark; top right on the phone) and pick
**Wi-Fi** or **USB cable**. The USB link goes through adb's port forwarding to a door on the
phone's internal address only (nothing on Wi-Fi or mobile data can reach it), with the same
pairing proof and encryption as Wi-Fi. While you've picked USB, Nyx stays on the cable and
relinks through it whenever it's plugged in. It needs scrcpy's adb and USB debugging.

## Optional extras

Nyx needs nothing but its two apps for notifications, texts, calls, files and Wi-Fi mirroring.
One free extra adds more, only if you want it:

| Extra | What it's for | Where | Get it |
|---|---|---|---|
| **scrcpy** | Mirror over USB, "USB quality over Wi-Fi", linking over the USB cable, Automatic clipboard, call sound without Bluetooth, and the one-time "Keep payment apps working" fix | Laptop | **Download scrcpy** on Nyx's Mirror page (or `winget install Genymobile.scrcpy`) |

## Updates

About once a day both apps ask GitHub for the newest Nyx release. When there is one you get a
notification, and a notice in the app until you update.

- **Laptop:** press **Update**. Nyx downloads the new exe, checks its size and SHA-256 against
  GitHub's list, puts it in place of the one you're running and restarts. No old copy is left. (A
  copy built with `register-package.ps1` can't replace itself: the button opens the release page.)
- **Phone:** press **Update**. Nyx downloads the new app, checks its size, SHA-256 and signing key,
  and Android asks you to confirm. The first time, Android asks to let Nyx install apps.

Pairing and settings stay. The check sends nothing about you or your devices, though GitHub sees
your internet address, as any website does. Switch it off in Settings > Check for updates once a
day (laptop) or Settings > Check once a day (phone).

Opening a newer exe you downloaded yourself closes an older Nyx that's still in the tray, and Start
with Windows follows the exe you last opened.

## Sending files

- **Laptop to phone:** drag files onto the Nyx window, press **Send file** (Overview or the
  tray panel), right-click files in File Explorer and pick **Send to > Nyx (phone)** or
  **Share > Nyx** (only with `register-package.ps1`), or run
  `Nyx.exe photo.jpg`. They land in the phone's `Download/Nyx`. (Settings > Show Nyx in File
  Explorer's Send to menu switches the Send to entry off.)
- **Phone to laptop:** share any photo or file and pick **Nyx**, or press **Send files**
  in the app. They land in the laptop's `Downloads\Nyx`.

Files travel in chunks over the same encrypted link, up to 4 GB each. The receiver keeps a
file only if its size and SHA-256 match, cleans its name (no folders, no reserved names) and
never opens it by itself.

## Open links on the other device

- **Phone to laptop:** on a web page, tap **Share > Nyx** and the page opens in the laptop's
  default browser. Shared text with no link (or several) goes to the laptop's clipboard instead.
- **Laptop to phone:** right-click any link (or the page) and pick **Open link on phone
  (Nyx)**, or click Nyx's toolbar button. This needs the small Nyx browser extension, for Chrome,
  Vivaldi, Edge or Brave: Nyx > Settings > Sharing > **Open on phone, in your browser > Add**, then in the
  browser open `chrome://extensions` (`vivaldi://extensions`), switch on **Developer mode**, click
  **Load unpacked** and pick the folder Nyx opened. The extension only talks to the Nyx app on
  this laptop (browser native messaging, no network port), and Nyx accepts only its extension.
  With `register-package.ps1`, apps with Windows' **Share** button can pick **Nyx** too. With the phone unlocked and Nyx allowed to display over other apps
  (the Auto clipboard setup asks for this), the page opens on the phone right away; otherwise a
  "Link from your laptop" notification appears: tap it. Shared text goes to the phone's clipboard.

Only plain `http`/`https` addresses are opened on either side, never files, apps or other
kinds of link.

## Your home page

Press the pencil at the top of Overview to edit it: drag a widget to move it, drag a side or bottom corner to resize it, press its cross to
take it away, and add others from the bar at the bottom (a clock, the phone's battery and its newest photos are there too).
With the keyboard: Tab to a widget, then the arrow keys move it, Shift and arrow keys resize it and Delete removes it.
**Settings > Home** has a small map of the page to do the same on, a switch for each widget, and Reset (which can be undone).
Hide the phone's own widget and it only shows while no phone is connected, so you can always pair.

## Now playing

What's playing on the phone (Spotify, YouTube, podcasts...) shows on Overview with its cover,
and play/pause, previous and next control it. It also appears in Windows' own media controls
(the volume pop-up), so the laptop's media keys work on the phone too; switch that off in
Settings > Control your phone's music here (and, under it, Phone music in Windows' media controls). Nothing to allow: Android shares this with
apps that have notification access, which Nyx already has.

YouTube gives Android a video's title but usually no picture, so Nyx on the phone asks youtube.com for the video
with exactly that title and channel and shows its picture (the app's icon if there's none). Only the title, the channel
and your phone's language are sent: no account, no cookies, though YouTube sees your internet address, as any website does. Switch it off in
Nyx on the phone: Settings > Music controls > YouTube pictures. Shorts tell Android nothing, so they show as "YouTube".

**Lyrics.** Press the microphone on Now playing to see the song's words, lit up as they're sung, in the card or over
the whole window (the arrows button switches, and Nyx remembers which); click a line (or the dots
under the cover) to go there. While the lyrics are open, the laptop asks these services
one after another and stops at the first that has the words timed:

1. [lrc.red](https://lrc.red): timed word by word
2. [BetterLyrics](https://betterlyrics.org): timed word by word
3. [LyricsPlus](https://github.com/ibratabian17/lyricsplus), with a backup server
4. [Unison](https://unison.betterlyrics.org): sent in by its community, with a backup server
5. [LRCLIB](https://lrclib.net): a big open library
6. [KuGou](https://www.kugou.com) (a Chinese music service): good for songs outside the English catalogue

Each is sent the song's title, artist, album and length, and nothing else; like any website, it sees your internet
address. Who the words came from shows under them. The services aren't part of Nyx, and the words belong to their
owners. Not every song has them.

Six looks, on the laptop and the phone: List, Stage, Glow, Orbit, Dots and Clock, with the cover's colour, red, white or
your own. On the laptop 1 to 6 switch between them, Space plays and pauses, F11 goes full screen.

It works the other way too: whatever plays on the laptop (Spotify, a YouTube tab in any browser,
anything that shows in Windows' media pop-up) shows on the phone, in a **Playing on your laptop**
card in Nyx and in Android's own media controls (notification shade and lock screen), with
play/pause and skip. Nothing plays on the phone; it's only the remote. Switch it off in the
laptop's Settings > Control this laptop's music from your phone. Nyx on the phone has its own
switches for both directions: Settings > Music controls.

## Dynamic island

A thin bar at the top of the laptop's main screen, there while Nyx runs (in the tray too). Press it and it opens into
tiles: now playing, a timer, the last things you copied, processor and memory, notes, a calendar, a clock, your phone,
one-tap actions (snip, mute, lock, focus, find phone, send a file, mirror), and any app, alone or in folders.

- **The pencil** edits it: drag to move, × takes a tile out, the corner arrow changes a widget's size, and an app dropped
  on a folder goes in. Settings > Island has the same tiles, and the rest: size (70 to 150%), its colour, accent and sound
  lines, and whether it's a bar, a pill with the time and your music, or hidden until you point at the top of the screen.
- **Hold it for 3 seconds** and it comes along with the pointer: drop it anywhere along the top of the screen. It settles
  in the middle when you let go near there.
- **Lyrics at the top** (off until you switch it on) shows the line being sung there. It asks the same services (except
  Unison) for each song you play, as the lyrics player does when you open it.
- It gets out of the way of games and full-screen video, and never takes the keyboard unless you click into a box.
- The clipboard list is kept in memory only, and skips what password managers copy.

## Live updates on the phone

While something is going on between the phone and the laptop, Nyx shows it as a live update: on Android 16 and
later a small chip at the top of the screen (by the clock) that opens into a card; on older Android an ongoing
notification.

- **Files** on their way, either direction, with how far along.
- **The laptop's timer** (from the island), counting down on the phone, with Pause, +1 min and Stop.
- **Find my phone** while the laptop rings it, with Stop.
- **Screen and sound sharing**: mirroring, the phone as the laptop's mic, and its sound on the laptop.

On the phone, Settings > **Live updates**: switch them off, pick which kinds show, and their look (colour, a few words or
just the icon in the chip, dots or a line for progress) with a moving preview and *Try it*. The chip itself is drawn
by Android in grey; the colour is for the card.

## Photos from your phone

Off until you tap **Settings > Photos on laptop** in Nyx on the phone (Android asks for photo access; on
Android 14+ you can pick "Select photos" to share only some). Then the **Photos** page shows your albums
(Camera, Screenshots, WhatsApp Images, Download and every other folder with pictures, and All photos). Open one to see
small previews of its pictures, newest first; more load as you scroll. Click one to open the full picture, or right-click to
copy it, share it (Windows' own share window) or show it in `Downloads\Nyx`. Only previews travel until you click; the full picture is
sent only when you ask. A new screenshot pops up on the laptop (Settings > Screenshots > Pop up new
screenshots switches that off). To stop, remove Nyx's photo access in Android's settings.

**Deleting:** right-click a picture and pick **Delete from phone**, or press **Select** to choose
several. Your phone always asks first, and nothing happens until you tap Allow there. Pictures go
to the phone's trash, where you can restore them for about 30 days. Needs Android 11 or newer.
A copy already opened on the laptop stays in `Downloads\Nyx`.

## Mousepad: pointer, keys, media and slides

On the phone, tap **Mousepad**:

- **Pad:** one finger moves the pointer, tap to click, tap then drag (or press and hold) to drag.
  Two fingers scroll, pinch to zoom, or tap for right click. Three fingers up shows all windows,
  sideways switches between them, and a tap is the middle button. The sliders button sets the
  pointer and scrolling speed.
- **Keys:** type on the phone and the text appears wherever the laptop's cursor is (any language,
  emoji too), with Esc, Tab, the Windows key and arrows. Tap the line at the top to hide what you type.
- **Media:** play/pause, skip, volume and mute for whatever plays on the laptop.
- **Slides:** big Previous and Next buttons for PowerPoint, Google Slides or a PDF, Start show,
  Black screen and End show. The phone's volume buttons flip slides too.

It works only while **Allow control from the phone** is on in the laptop's Settings, only from
your paired phone, and only with a fixed list of keys (no other shortcuts than zoom and the window gestures above). Windows doesn't
let any app type into the sign-in screen or into apps running as administrator.

## Controller: play the laptop's games with your phone

On the phone, tap **Controller** (Tools, the Home shortcuts, or the gamepad button in Mousepad) and
hold it sideways. The sliders button in the middle picks the layout:

- **Xbox:** left stick above the d-pad, A B X Y. Games see an Xbox 360 controller.
- **PlayStation:** d-pad above, sticks level, ✕ ○ □ △ and a touchpad button. Games see a PS4
  controller, or an Xbox one if you turn on **Show games an Xbox controller**.

Other settings: size, sticks that start where your thumb lands, soft triggers, and rumble.

Games need the free [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases/latest) driver on the
laptop. **Settings > Phone control > Get the controller driver** installs it with winget, Windows' own
installer, and Windows asks once. It's signed, but its author no longer updates it; everything else in Nyx works without it.

Like Mousepad, it needs **Allow control from the phone** and your paired phone. The controller is
only plugged in while that screen is open, and lets go if the phone goes quiet for a second.

## Laptop screenshots on your phone

In Nyx on the phone, tap **Tools > Screenshots** (you can put it on Home): the 30 newest pictures in the laptop's Screenshots
folder. Tap one to see it, pinch to zoom, and **Save to phone** puts the full picture in
Downloads/Nyx. **Share** sends it to any app on the phone (and keeps it in Downloads/Nyx), and **Delete**
moves it to the laptop's Recycle Bin after asking you. Press and hold to pick several.

Press **Ctrl + Alt + S** on the laptop: the screen the pointer is on holds still. Drag over the part you
want (Enter takes all of it, Esc cancels), and the phone pops up asking whether to share it. Tap **Share** and pick the app and person. Choose other keys (or none) in the
laptop's Settings, where you can also have it ask after every other screenshot. Only a small preview is sent unless you do, and it isn't shown on a locked screen. Otherwise nothing is sent until
you open that screen, and nothing stays on the phone unless you save or share it. Pictures OneDrive keeps only online are left out. Switch it off in the laptop's Settings.

## Lock when you walk away

Off unless you switch it on (Settings > Lock the laptop when your phone leaves). When the link
to your phone has been gone for a minute and the laptop has been left alone for a minute, Nyx shows a notice and locks
Windows 15 seconds later; move the mouse or press a key to stay. It waits while a video or music
plays, sound comes out or an app is full screen. It locks once per departure, never while you're
typing, not when you press Disconnect, and not when the laptop wakes from sleep. Nyx never unlocks the laptop.

## Shared clipboard

- **Laptop to phone:** copy any text on the laptop and it's ready to paste on the phone.
- **Phone to laptop:** Android only lets the app in front read the clipboard, so after
  copying on the phone either open Nyx, long-press the Nyx icon and pick **Send clipboard**,
  tap the **Send clipboard** quick-settings tile (Nyx > Settings > Quick settings buttons), use the button in
  Nyx's notification, or share the text to **Nyx**.
- **Phone to laptop, automatic (optional):** plug the phone in by USB with USB debugging on,
  press **Settings > Sharing > Automatic clipboard > Set up** on the laptop, then in Nyx on the phone tap
  **Settings > Auto clipboard** and allow **Display over other apps** (and device logs, if Android asks).
  From then on phone copies arrive by themselves. How it works: the one-time grant lets Nyx
  read the phone's system log, where Android notes every copy; Nyx looks only for that note,
  then shows an invisible 1-pixel window for a split second (Android only lets the app in front
  read the clipboard). After the phone restarts, open Nyx once to start it again. Turn it off
  with the same Auto clipboard button.

Text only, up to 100,000 characters, over the same encrypted link. Passwords copied from a
password manager (marked private on Windows or sensitive on Android) never leave the device.
Turn it off in Settings > Share clipboard with your phone.

## iPhone notifications (beta)

No app on the iPhone: Nyx reads notifications through Apple's Notification Center Service
over Bluetooth LE, the way smartwatches do.

1. Windows Settings > Bluetooth & devices > Add device > Bluetooth, with the iPhone's
   Bluetooth settings open; confirm the code on both.
2. On the iPhone: Settings > Bluetooth > (i) next to the laptop > **Share System Notifications**.
3. Nyx > Settings > Notifications > **Connect iPhone**.

iPhone notifications join the same list as Android ones, and dismissing one on the laptop
clears it on the iPhone where the iPhone allows it. While no Android phone is linked, the
top-bar pill shows the iPhone with the green Online dot, and the pill's link card lists the
iPhone too. What else an iPhone can and can't do with Nyx is in [docs/iphone-plan.md](docs/iphone-plan.md). The protocol code is tested against
Apple's specification; the Bluetooth connection still needs testing on real iPhones.

## Call sound on the laptop

Answering and dialling always work, because the phone does them (declining and hanging up need Android 9 or
newer). Switch on **Talk through this laptop** (Calls page, or Settings > General > Calls) and a call's sound comes too.

Calls you answer or dial on the laptop then use the speakers or headphones and the mic that are set as
default in Windows, and Nyx shows which. (Software that comes with a headset often puts an output of its
own in between, "7.1 Surround Sound" say. Nyx then takes the call to the headset itself.) For a call you
took on the phone, press **Sound here** at the top of Nyx; **To phone** gives it back. On the phone,
**Settings > Sharing > Calls on laptop** says what's missing, if anything.

There are two ways for the sound to get here.

### Over Wi-Fi or the cable

Nyx uses this one whenever it can. The sound goes where everything else goes, encrypted, and Bluetooth can
stay off. It needs Android 12 or newer, and once:

1. scrcpy on the laptop (**Download scrcpy** on the Mirror page): it brings adb along.
2. **USB debugging** switched on in the phone's Developer options.
3. The phone **plugged in for a moment**. Allow the laptop to use USB debugging when the phone asks.

Nyx then starts a small helper on the phone, and you can unplug it. Leave USB debugging on: the helper ends
when that is switched off, when the phone restarts, or when you turn call sound off or pick Bluetooth. After
that, plug the phone in once more. Nyx says when it's time.

In the first call Nyx asks whether they can hear you. How a mic gets into a call differs from phone to
phone, so if they can't, Nyx tries the next way, and remembers the one that worked. **They can't hear me**
on the Calls page does the same at any time.

**Why a helper, and what it may do.** Android keeps a call's sound from every app; only what is started over
USB debugging gets near it. The helper is a part of Nyx's own app. It opens no door of its own: it comes to Nyx on
the phone, and both prove to each other that they belong to your pairing. It touches a call's sound only while
your paired laptop asks for it, and Nyx sends that on encrypted, like everything else. Emergency calls stay on the
phone. While it's there, Nyx's own mirror uses it too (see Screen mirroring).

### Over Bluetooth

For older phones, while the helper isn't there, or because you like it better (**Use Bluetooth instead** on
the Calls page). To your phone, the laptop is then a Bluetooth headset. It needs:

- **Bluetooth on, on both.** Nyx offers to switch the laptop's on.
- **The phone paired with the laptop** in Windows' Bluetooth settings, with calls allowed when
  the phone asks. (Nyx's own link can stay on Wi-Fi.)
- **One Windows question, the first time.** See below why.

You can also pick the laptop in the phone's own call screen, as with any headset. Moving a call from Nyx
needs Windows 11; on Windows 10, pick the laptop on the phone. After you've been out of range the link comes
back by itself, at the latest when somebody calls.

**Two calls at once.** Answering or dialling a second one puts the first on hold; if the second one
hangs up, **Resume** brings the first back. (That button needs the Bluetooth way: over Wi-Fi or the cable,
resume on the phone.) Decline turns down only the new caller, which needs Android 12 or newer: before that,
Android lets an app end only the call you're in, so Nyx asks you to decline on the phone instead.

**If Bluetooth doesn't connect**, Nyx says why: Bluetooth off on either side, not paired, Windows' privacy page
keeping calls from apps, or another app holding the phone's calls (Microsoft Phone Link, or Windows'
own Mobile devices). If everything is on and paired and it still only waits, lay the phone right beside
the laptop, and switch Bluetooth off and on, on both. If it only works that close, the laptop's Bluetooth
is weak (its antenna cable may have come loose inside): use the way over Wi-Fi, have that looked at, or get a
small USB Bluetooth adapter. If Windows ever stops noticing your calls, Nyx says so and offers to restart the
laptop's Bluetooth.

**Why Windows asks (Bluetooth only).** Windows hands calls only to apps it can name, as it can with apps from the
Store. A downloaded program has no such name, so Nyx makes itself a tiny package: a name, the icon and
the permissions it asks for, no program in it, pointing at your `Nyx.exe`. Windows wants it signed, so
the admin copy of Nyx makes a certificate on the spot, signs with it, throws its key away, and has
Windows trust the certificate only until the package is in: seconds later it's taken out again. Nothing
on the laptop trusts anything new afterwards. Uninstalling Nyx removes the package.

## Screen mirroring

The Mirror page uses [scrcpy](https://github.com/Genymobile/scrcpy). If it isn't
installed, **Download scrcpy** gets the official Windows release from GitHub (11 MB), checks its
size and SHA-256 and unpacks it to `%LOCALAPPDATA%\Nyx\scrcpy`. No admin rights, and nothing is
downloaded unless you press it. A scrcpy you already have is used instead. Then:

- **USB:** turn on USB debugging on the phone, plug in, press Mirror over USB.
- **Wi-Fi, no cable (Android 11+):** turn on Developer options > Wireless debugging. The
  first time, tap "Pair device with pairing code" and type its port and code into Nyx's
  Pair boxes. After that, Mirror over Wi-Fi finds the phone by itself (Android changes the
  port every time; Nyx looks it up over the network).
- **Android 10 and older:** "Use the cable once instead" switches on the classic Wi-Fi mode
  (once per phone restart).

**Nyx's own Wi-Fi mirror** (no developer options): press Mirror over Wi-Fi and the phone asks
one question, "Start?" (Android 14+ always shares the whole screen, so there's no app picker).
With laptop control on, the question pops up by itself; otherwise tap Nyx's notification.

**No question, and no red button at the top of the phone.** Android shows both for every app that shares the
screen, and no app can hide them. Nyx's helper, the one that brings a call's sound to the laptop, doesn't need them:
while it runs, Nyx's own mirror starts straight away, the top of the screen stays clean, and all sound comes
through, Spotify's too. So it takes what the helper takes: **Talk through this laptop** on, USB debugging on, and
the phone plugged in once since its last restart. While you mirror, a quiet notification on the phone says so, with a
**Stop** button. Notifications on the phone stay readable on the laptop, as with scrcpy; screens that apps
protect (banking, passwords) stay black. Without the helper, with that notification switched off, or if it gets no picture, it's Android's way again.
To skip the question for good, plug the phone in by USB once and press **Stop asking on the
phone** (Android's own setting, set over adb; press again to undo). Only your paired laptop
can start it, over Nyx's encrypted link.

**Clicking on the phone from the laptop** needs one of these, once:
- **Plug the phone in by USB** with USB debugging on (or use scrcpy over Wi-Fi). Nyx sees it
  and sets laptop control up by itself; from then on it switches on only while you mirror. On
  Xiaomi, Redmi and POCO phones also turn on Developer options > **USB debugging (Security
  settings)**, or Android blocks clicks from the laptop (scrcpy's too); Nyx tells you if so.
- Or on the phone, **Settings > Allow laptop control** and turn on *Nyx: control from laptop*.
  When a mirror starts without it, the phone offers this itself in a notification.
  Android 13+ greys that switch out for apps installed from a file: tap it once, come back, and
  the button turns into **Unlock laptop control**, which opens App info, where ⋮ > **Allow
  restricted settings** lifts the lock.

**USB quality over Wi-Fi** (off until you switch it on, Mirror page): whenever the phone is plugged in,
Nyx turns on its Wi-Fi debugging (port 5555, until the phone restarts). Mirror over Wi-Fi then
opens scrcpy over Wi-Fi: up to 120 fps, notifications stay visible (Android hides them during
their own screen sharing), Spotify's sound comes through, and the phone asks nothing. The first
time, tick "Always allow from this computer" on the phone. Without it, Nyx's own mirror is used.

The picture is real video: the phone's hardware H.264 encoder (720x1600, up to 120 fps) and
Windows' built-in decoder in low-latency mode, 100+ fps while things move. If
either side can't do video, it falls back to a JPEG per frame.
The scrcpy mirror window gets sound controls in its top-right corner: a round speaker button
mutes the phone's sound on the laptop, and pointing at it slides out a volume bar (drag, click or
scroll; Nyx remembers the level for the next mirror). If there's no sound at all, check the phone's media volume:
scrcpy records the sound after the volume, so a phone turned all the way down sends silence
(Nyx warns you when it is).

The phone's screen stays on (dimmed) while mirroring, because Android ends its screen sharing when
the phone locks. Turning the phone sideways turns the window too.

With sound, the sound *moves* to the laptop: the phone's media is muted while it streams and
comes back when it ends (the window's speaker button sends it back to the phone). Without
Nyx's helper, sound that Android can't capture stays on the phone and the window says so: Spotify plays through
Android's low-latency path, which no app can capture. For Spotify on the laptop, use the helper,
Spotify's own "Connect to a device", or Mirror over USB with sound.

## Phone as a webcam

Use the phone's camera in Google Meet, Zoom, Teams, Discord or anything else that takes a
webcam, over Wi-Fi, so you can move around.

1. Calls only see cameras Windows knows about, so Nyx shows the phone in the free
   **OBS Virtual Camera** that [OBS Studio](https://obsproject.com/download) installs. Press
   **Get OBS** on the Mirror page: Nyx installs OBS with winget, Windows' own installer (it
   checks the download), and Windows asks once. OBS itself doesn't need to be running.
2. Mirror > **Use phone camera**, or on the phone **Tools > Webcam**.
3. In the call's camera menu, pick **OBS Virtual Camera** (Meet: the arrow next to the camera
   button). Calls remember it.

On the phone: **0.5×** switches to the ultra-wide lens where there is one, **Flip** to the
front camera, **Stop** ends it. Go home or open another app and it keeps filming in a small
picture-in-picture window. Each session gets a fresh AES-256-GCM key sent inside Nyx's
encrypted link. Hold the phone sideways for the full width of the call's picture; upright, the
whole picture is shown with bars at the sides (or filled, with the Mirror page's switch).

## Phone as a microphone

Talk into the phone in a call (with Android's echo and noise cancelling), on its own or with
the webcam (the **Mic** button on the phone's webcam screen).

1. Calls only see microphones Windows knows about, so Nyx plays the phone's voice into the
   free [VB-Audio Virtual Cable](https://vb-audio.com/Cable/). Press **Get VB-Cable** on the
   Mirror page: Nyx downloads it from vb-audio.com, runs its installer only if Windows confirms
   it's validly signed by VB-Audio, and Windows asks once. Some laptops need a restart before
   the new microphone shows.
2. Mirror > **Use phone mic**, or on the phone **Tools > Microphone**.
3. In the call, pick **CABLE Output (VB-Audio Virtual Cable)** as the microphone.

The phone shows a notification with **Stop** while it's in use, and keeps going while you use
other apps. 48 kHz mono, 20 ms packets, each sealed with a fresh session key.

## Phone audio on the laptop

Mirror > **Play phone audio** (or on the phone, **Sound on laptop**): the phone's
music, videos and games play through the laptop's speakers or headphones, over Wi-Fi.
Android 10+ captures what apps play after the same "Start sharing?" question as screen
sharing; apps can opt out (calls and some streaming apps do), and Spotify's sound can't be
captured at all. While it streams, the phone's own speaker is muted, so the sound plays in
one place. 48 kHz stereo, sealed with a
fresh key per session. The phone shows a notification with **Stop** while it's on.

## Phone as a second screen

Extend the laptop's desktop onto the phone, like a second monitor, and use it like a
touchscreen: the phone's fingers reach Windows as real touch input, so swipe scrolls, pinch
zooms and long-press right-clicks, and the laptop's own mouse pointer stays where it is.
**Stop** on the phone ends it; the laptop takes its windows back and switches the virtual
screen off again.

1. Windows needs an extra display to extend onto. Press **Mirror > Get the virtual display**:
   Nyx downloads the free, open-source
   [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) from its
   official GitHub release (one fixed version, checked against its SHA-256 before use), and
   installs it with one display, phone-shaped sizes included. Windows asks once (tap Yes, and
   Install if it asks about the driver). Already have it? The button doesn't show.
2. Mirror > **Extend to phone**, or on the phone **Tools > Second screen**. If Windows went
   back to one screen (it does after sleep or a restart), Nyx extends it again.
3. The new screen starts empty, like any new monitor. On the phone, tap **Windows** to
   bring one of the laptop's windows over (tap one marked **Here** to send it back), or drag a
   window off the edge of the laptop screen, or press Win+Shift+→ on it.

**Sound.** Each program's sound goes with its window: a video you brought to the phone plays on
the phone, Spotify on the laptop keeps playing on the laptop. On the phone, **Sound > Turn off**
sends it to the laptop while the video stays, and **Turn on** (or turning the volume up there,
with the phone's keys too) brings it back. Under **More** there, or on the laptop under Mirror > **Laptop sound on your
phone**, everything can play on the phone, or one program can be fixed to either side.

- Calls (Discord, Teams, WhatsApp) stay on the laptop, with its microphone. Windows lets no
  program pick up a call's sound, so Nyx leaves it alone.
- A program that doesn't let its sound be picked up stays on the laptop too, and the list says so.
- Something meant for the phone is silent on both? Its own volume may be at 0 (Spotify's slider,
  say). The list says that, too.
- A browser has one sound for all its windows and tabs: it goes with the window that plays. Two
  things at once in one browser can't be split; use Spotify's own app, or a second browser.
- What plays on the phone is turned down here in Windows' volume mixer meanwhile, and gets its
  volume back at once when it ends, also if Nyx is closed halfway.

**Play on the phone** in the same place (on the phone: Tools > **Laptop sound here**) makes the
phone the laptop's speaker without a second screen, with the phone's screen off too.

The phone must be on the Wi-Fi link. Every session gets a fresh AES-256-GCM key sent
inside Nyx's encrypted link; the picture is H.264 video, up to 60 a second, and an unchanged
screen isn't sent again. Touches only ever land on the extra display.

## Waking the laptop from the phone

**Wake** sends a Wake-on-LAN signal to the laptop's Wi-Fi. The phone's **Requests to laptop**
card shows it waiting, then "The laptop is awake" or, after 40 seconds, that it didn't wake.
That card also follows Lock, Sleep, Restart and Shut down (with Cancel during the 15-second
countdown) and files you send, and hides when nothing is pending.

Windows only wakes from Wi-Fi when its Wi-Fi card's **Wake on Magic Packet** is on. Nyx's
Settings shows whether it is, and **Let the phone wake this laptop** turns it on (Windows asks
for permission; the Wi-Fi drops for a few seconds). The phone sends the wake signal both to the
network's broadcast address and to the laptop's own address, which gets through more often on
Wi-Fi. On battery, Modern Standby may switch the Wi-Fi off during long sleeps; plugged in, it
stays reachable. (Turning just the screen off doesn't help on these laptops: Windows goes into
standby anyway.)

Some laptops (Modern Standby with some Wi-Fi cards) never list the Wi-Fi card as able to wake
them; then Wake works only while the laptop is awake or after it wakes for another reason.

## Tests

    dotnet test tests/Nyx.Tests                           (laptop)
    cd android && gradlew testDebugUnitTest lintRelease   (phone)

Both suites check the same encryption "known answers", generated independently with
Python's cryptography library, so phone, laptop and reference agree byte for byte. The
laptop tests also run the full Wi-Fi handshake against a separately written fake phone
that misbehaves in every way it can: wrong key, wrong id, forged proof, garbage,
silence, tampered frames and oversized lines.

One laptop test listens on Nyx's discovery port, so close Nyx before running the suite. Three more use the
real screen, taskbar and speakers (a small window shows up, the sound goes off for two seconds): they are
skipped unless `NYX_HANDS_ON=1` is set, as it is on GitHub.

## Releasing

**Downloads.** `build-release.ps1` runs every test and builds the two downloads into
`dist/release/`: `Nyx-windows-x64.exe` (one self-contained exe, nothing else to
install) and `Nyx-phone.apk`.

**Automatic.** Publish a release on GitHub (tag like `v1.9.1`) and the *Release* workflow
builds both and attaches them. The *CI* workflow runs all tests on every push.

**Phone signing.** Phones only install signed APKs. Create a release key once (see
`android/keystore.properties.example`), keep it private, and either:
- locally: copy the example to `android/keystore.properties` (git-ignored), or
- on GitHub: add the secrets `ANDROID_KEYSTORE_BASE64`, `ANDROID_STORE_PASSWORD`,
  `ANDROID_KEY_ALIAS` and `ANDROID_KEY_PASSWORD`.

Never commit the keystore or its passwords. Keep a backup: without it you can't ship
updates that install over the old app.

**Update notices.** People are told once a published release (not a draft or pre-release) has a tag
like `v1.9.1` and both files attached. Raise `<Version>` in `desktop/PhoneBridge.csproj` and
`versionName` **and** `versionCode` in `android/app/build.gradle.kts` first: an app that doesn't know
it's the new version would keep offering it.

**Website.** `docs/` is a one-page site for GitHub Pages: Settings > Pages > Deploy from a
branch > `main`, folder `/docs`. Its download buttons always point at the latest release.

**Windows signing.** `Nyx-windows-x64.exe` isn't code-signed yet, so Windows SmartScreen
asks people to confirm the first time (see ROADMAP.md).

## Known limits

- Wake works from sleep only; a fully shut-down laptop has its Wi-Fi off too. The
  laptop's network adapter must allow "wake on magic packet".
- Some routers stop devices talking to each other ("client isolation", common on guest
  and campus Wi-Fi). Nyx falls back to Bluetooth there.
- Texts are SMS only; MMS and RCS chats aren't included.
- Some phone makers (Xiaomi, Oppo, Vivo, Realme) close background apps: set Nyx's
  battery use to "No restrictions".

Icons are from [Feather](https://feathericons.com) (MIT licence).
