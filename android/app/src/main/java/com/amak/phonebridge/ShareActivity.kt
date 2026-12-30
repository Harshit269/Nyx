package com.amak.phonebridge

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast

/**
 * "Nyx" in Android's share sheet: share any photo or file and it goes to the linked laptop.
 * No screen of its own. The files are opened right away, while the share still allows it.
 */
class ShareActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Android's share sheet is trusted. Any other app that opens this screen directly (it has to
        // be, for the share sheet to reach it) could otherwise put text on the laptop's clipboard or
        // open a link there without you knowing: so it asks first.
        val from = if (Build.VERSION.SDK_INT >= 34) try { launchedFromPackage } catch (e: Exception) { null } else null
        if (from != null && from !in TRUSTED && from != packageName) { confirm(from); return }
        // Android only names the sender when that app agrees to it, and its own share sheet usually
        // doesn't (seen on Android 14), so "unknown" is the normal case. Files are fine then: they can
        // only be ones that app could read anyway, and they land as downloads. But opening a link
        // or changing the laptop's clipboard happens there by itself, so those ask first.
        if (from == null && silentOnLaptop()) { confirm(null); return }
        go()
    }

    /** A link to open or text for the clipboard: what would take effect on the laptop unseen. */
    private fun silentOnLaptop(): Boolean {
        val uris = try { urisOf(intent) } catch (e: Exception) { emptyList() }
        val text = try { intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString() } catch (e: Exception) { null }
        return uris.isEmpty() && !text.isNullOrBlank()
    }

    private fun confirm(from: String?) {
        val who = if (from == null) "An app" else try { packageManager.getApplicationLabel(packageManager.getApplicationInfo(from, 0)).toString() } catch (e: Exception) { from }
        val text = try { intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString() } catch (e: Exception) { null }
        val count = try { urisOf(intent).size } catch (e: Exception) { 0 }
        val what = when {
            count == 1 -> "a file"
            count > 1 -> "$count files"
            !text.isNullOrBlank() -> "\"" + text.take(200) + (if (text.length > 200) "…" else "") + "\""
            else -> "nothing"
        }
        android.app.AlertDialog.Builder(this)
            .setTitle("Send to your laptop?")
            .setMessage(when {
                count == 0 && Links.find(text) != null -> "$who wants to open this link in your laptop's browser:\n\n" + Links.find(text)
                count == 0 && !text.isNullOrBlank() -> "$who wants to put this on your laptop's clipboard:\n\n$what"
                else -> "$who wants to send $what to your laptop."
            })
            .setPositiveButton("Send") { _, _ -> go() }
            .setNegativeButton("Cancel") { _, _ -> finish() }
            .setOnCancelListener { finish() }
            .show()
    }

    private fun go() {
        val uris = try { urisOf(intent) } catch (e: Exception) { emptyList() } // another app may put anything in it
        val svc = LinkService.instance
        val text = try { intent.getCharSequenceExtra(Intent.EXTRA_TEXT) } catch (e: Exception) { null }
        val link = if (uris.isEmpty()) Links.find(text?.toString()) else null
        when {
            // a shared web link opens in the laptop's browser
            link != null && (svc == null || LinkService.linkKind.isEmpty()) ->
                toast("Your laptop isn't linked. Open Nyx on the phone, with the laptop on the same Wi-Fi.")
            link != null -> {
                svc!!.send(org.json.JSONObject().put("t", "open_url").put("url", link))
                toast("Opening on your laptop")
            }
            // other shared text (a link, a note, Android's copy preview) goes onto the laptop's clipboard
            uris.isEmpty() && !text.isNullOrBlank() -> toast(ClipShare.say(ClipShare.send(text.toString(), onlyIfNew = false)))
            uris.isEmpty() -> toast("Nothing to send.")
            svc == null || LinkService.linkKind.isEmpty() -> toast("Your laptop isn't linked. Open Nyx on the phone, with the laptop on the same Wi-Fi.")
            else -> {
                if (uris.size > 50) android.widget.Toast.makeText(this, "The first 50 are sent. Send the rest after.", android.widget.Toast.LENGTH_LONG).show()
                // opening one from a cloud drive can take a while: not on the screen's own thread
                kotlin.concurrent.thread(name = "share") {
                    val files = uris.take(50).mapNotNull { FileShare.open(this, it) }
                    runOnUiThread {
                        if (files.isEmpty()) toast("Couldn't open that file.")
                        else {
                            svc.sendFiles(files)
                            toast(if (files.size == 1) "Sending ${files[0].name} to your laptop" else "Sending ${files.size} files to your laptop")
                        }
                        finish() // (only now: Nyx may read them while this is open)
                    }
                }
                return
            }
        }
        finish()
    }

    companion object {
        /** Android's own share sheets: what they hand over, you picked yourself. */
        private val TRUSTED = setOf("android", "com.android.intentresolver", "com.android.systemui")
    }

    private fun toast(s: String) = Toast.makeText(applicationContext, s, Toast.LENGTH_LONG).show()

    @Suppress("DEPRECATION")
    private fun urisOf(i: Intent): List<Uri> = when (i.action) {
        Intent.ACTION_SEND ->
            listOfNotNull(if (Build.VERSION.SDK_INT >= 33) i.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
                          else i.getParcelableExtra(Intent.EXTRA_STREAM))
        Intent.ACTION_SEND_MULTIPLE ->
            (if (Build.VERSION.SDK_INT >= 33) i.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java)
             else i.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM)) ?: emptyList()
        else -> emptyList()
    }
}
