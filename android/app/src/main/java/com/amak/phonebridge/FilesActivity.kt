package com.amak.phonebridge

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.TextUtils
import android.text.format.DateUtils
import android.text.format.Formatter
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.BaseAdapter
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.TextView
import org.json.JSONObject
import kotlin.math.roundToInt

/**
 * The folders you chose on the laptop. Looking only: names come over, and a file comes when you
 * tap it and say Save or Open. Nothing on the laptop can be changed from here.
 */
class FilesActivity : Activity() {
    companion object {
        private val main by lazy { Handler(Looper.getMainLooper()) }
        private var current: FilesActivity? = null

        fun onMessage(o: JSONObject) {
            val list = parse(o)
            main.post { current?.got(o, list) }
        }

        /** A file from the laptop is in Downloads/Nyx: maybe one to open. */
        fun arrived(name: String, uri: Uri) = main.post { current?.gotFile(name, uri) }

        fun parse(o: JSONObject): List<Item> {
            val a = o.optJSONArray("items") ?: return emptyList()
            return (0 until minOf(a.length(), 800)).mapNotNull { a.optJSONObject(it) }.map {
                Item(it.optString("name").take(300), it.optBoolean("dir"), it.optInt("folder", -1), it.optLong("size", -1), it.optLong("time"), it.optBoolean("cloud"))
            }.filter { it.name.isNotEmpty() && '/' !in it.name }
        }

        fun up(way: String) = way.substringBeforeLast('/', "")
        fun into(way: String, name: String) = if (way.isEmpty()) name else "$way/$name"
    }

    class Item(val name: String, val dir: Boolean, val folder: Int, val size: Long, val time: Long, val cloud: Boolean)

    private lateinit var P: MainActivity.Palette
    private lateinit var title: TextView
    private lateinit var sub: TextView
    private lateinit var empty: TextView
    private var items = emptyList<Item>()
    private var folder = -1
    private var folderName = ""
    private var way = ""
    private var openWhenHere = ""
    private val list = Adapter()
    private var dialog: android.app.Dialog? = null

    private fun dp(v: Int) = (v * resources.displayMetrics.density).roundToInt()
    private fun linked() = LinkService.instance != null && LinkService.linkKind.isNotEmpty()

    override fun attachBaseContext(base: Context) {
        super.attachBaseContext(base)
        val mode = Looks.mode(Looks.get(base), base.resources.configuration.uiMode)
        if (mode != base.resources.configuration.uiMode) applyOverrideConfiguration(Configuration().also { it.uiMode = mode })
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val dark = (resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES
        P = MainActivity.Palette(dark)
        window.statusBarColor = P.canvas
        window.navigationBarColor = P.canvas
        @Suppress("DEPRECATION")
        window.decorView.systemUiVisibility = if (dark) 0 else View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR
        savedInstanceState?.let { folder = it.getInt("folder", -1); folderName = it.getString("name", ""); way = it.getString("way", "") }

        val root = LinearLayout(this)
        root.orientation = LinearLayout.VERTICAL
        root.setBackgroundColor(P.canvas)
        root.fitsSystemWindows = true
        val head = LinearLayout(this)
        head.gravity = Gravity.CENTER_VERTICAL
        head.setPadding(dp(8), dp(14), dp(16), dp(10))
        val back = ImageView(this)
        back.setImageResource(R.drawable.ic_chevron)
        back.rotation = 180f
        back.scaleType = ImageView.ScaleType.CENTER
        back.imageTintList = ColorStateList.valueOf(P.ink)
        back.contentDescription = "Back"
        back.background = RippleDrawable(ColorStateList.valueOf(P.line), null, shape(P.ink, 24))
        back.setOnClickListener { goBack() }
        head.addView(back, LinearLayout.LayoutParams(dp(48), dp(48)))
        val names = LinearLayout(this)
        names.orientation = LinearLayout.VERTICAL
        title = label("", 22f, P.ink, true).also { it.maxLines = 1; it.ellipsize = TextUtils.TruncateAt.MIDDLE }
        sub = label("", 13f, P.text2, false).also { it.maxLines = 1; it.ellipsize = TextUtils.TruncateAt.START }
        names.addView(title)
        names.addView(sub)
        head.addView(names, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(4) })
        root.addView(head)

        val body = android.widget.FrameLayout(this)
        val lv = ListView(this)
        lv.divider = null
        lv.isVerticalScrollBarEnabled = false
        lv.clipToPadding = false
        lv.setPadding(dp(16), dp(4), dp(16), dp(24))
        lv.adapter = list
        lv.setOnItemClickListener { _, _, i, _ -> items.getOrNull(i)?.let { tap(it) } }
        body.addView(lv, android.widget.FrameLayout.LayoutParams(-1, -1))
        empty = label("", 15f, P.text2, false)
        empty.gravity = Gravity.CENTER
        empty.setPadding(dp(32), 0, dp(32), dp(60))
        body.addView(empty, android.widget.FrameLayout.LayoutParams(-1, -1))
        root.addView(body, LinearLayout.LayoutParams(-1, 0, 1f))
        setContentView(root)
    }

    override fun onSaveInstanceState(o: Bundle) {
        super.onSaveInstanceState(o)
        o.putInt("folder", folder); o.putString("name", folderName); o.putString("way", way)
    }

    override fun onResume() { super.onResume(); current = this; ask() }
    override fun onPause() { super.onPause(); if (current === this) current = null }
    override fun onDestroy() { try { dialog?.dismiss() } catch (e: Exception) {}; super.onDestroy() }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() = goBack()

    private fun goBack() {
        when {
            folder < 0 -> { finish(); return }
            way.isEmpty() -> { folder = -1; folderName = "" }
            else -> way = up(way)
        }
        ask()
    }

    private fun ask() {
        title.text = if (folder < 0) "Laptop files" else way.substringAfterLast('/').ifEmpty { folderName }
        sub.text = if (folder < 0) "The folders you chose there. Looking only." else (listOf(folderName) + way.split('/').filter { it.isNotEmpty() }).joinToString(" › ")
        items = emptyList()
        list.notifyDataSetChanged()
        if (!linked()) { tell("Your laptop isn't linked."); return }
        tell("Loading…")
        LinkService.instance?.send(JSONObject().put("t", "get_files").put("folder", folder).put("way", way))
        val asked = "$folder/$way"
        main.postDelayed({ if ("$folder/$way" == asked && empty.text == "Loading…") tell("The laptop didn't answer. It needs Nyx 1.9.") }, 10_000)
    }

    private fun tell(s: String) { empty.text = s; empty.visibility = if (s.isEmpty()) View.GONE else View.VISIBLE }

    private fun got(o: JSONObject, l: List<Item>) {
        if (o.optString("t") == "pc_file_no") { openWhenHere = ""; toast(o.optString("msg").take(200)); return }
        if (!o.optBoolean("on")) {
            tell("This is off on your laptop.\n\nThere, open Nyx > Settings > Phone control, switch on Folders on your phone and add the folders you want to see here.")
            return
        }
        if (o.optInt("folder", -1) != folder || o.optString("way") != way) return // an older answer
        items = l
        list.notifyDataSetChanged()
        tell(when {
            o.optString("msg").isNotEmpty() -> o.optString("msg").take(200)
            l.isNotEmpty() -> ""
            folder < 0 -> "No folders yet. Add some on the laptop: Nyx > Settings > Phone control > Folders on your phone."
            else -> "This folder is empty."
        })
        if (o.optBoolean("more")) sub.text = "The first ${l.size} things here"
    }

    private fun tap(i: Item) {
        if (i.dir) {
            if (folder < 0) { folder = i.folder; folderName = i.name; way = "" } else way = into(way, i.name)
            ask()
            return
        }
        if (i.cloud) { toast("It's only in the cloud. Open it on the laptop once first."); return }
        val b = android.app.AlertDialog.Builder(this)
            .setTitle(i.name)
            .setMessage(about(i) + "\nA copy goes to Downloads/Nyx on this phone.")
            .setNegativeButton("Save") { _, _ -> get(i, false) }
        // before Android 10 the copy is in Nyx's own folder, which other apps can't open
        if (android.os.Build.VERSION.SDK_INT >= 29) b.setPositiveButton("Open") { _, _ -> get(i, true) }
        dialog = b.show()
    }

    private fun get(i: Item, open: Boolean) {
        if (!linked()) { toast("Your laptop isn't linked."); return }
        openWhenHere = if (open) FileShare.safeName(i.name) else ""
        LinkService.instance?.send(JSONObject().put("t", "get_file").put("folder", folder).put("way", into(way, i.name)))
        toast("Getting ${i.name}…")
    }

    private fun gotFile(name: String, uri: Uri) {
        if (openWhenHere != name) return
        openWhenHere = ""
        try {
            startActivity(Intent.createChooser(Intent(Intent.ACTION_VIEW)
                .setDataAndType(uri, contentResolver.getType(uri) ?: "*/*").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), name))
        } catch (e: Exception) { toast("Saved in Downloads/Nyx. No app here opens it.") }
    }

    private fun about(i: Item) = listOf(
        if (i.size >= 0) Formatter.formatFileSize(this, i.size) else "",
        if (i.time > 0) DateUtils.formatDateTime(this, i.time, DateUtils.FORMAT_SHOW_DATE or DateUtils.FORMAT_ABBREV_MONTH) else "",
        if (i.cloud) "only in the cloud" else "").filter { it.isNotEmpty() }.joinToString(" · ")

    private fun toast(s: String) = android.widget.Toast.makeText(this, s, android.widget.Toast.LENGTH_LONG).show()

    private fun shape(fill: Int, r: Int) = GradientDrawable().also { it.setColor(fill); it.cornerRadius = dp(r).toFloat() }

    private fun label(s: String, size: Float, color: Int, bold: Boolean) = TextView(this).also {
        it.text = s
        it.textSize = size
        it.setTextColor(color)
        it.typeface = Typeface.create(if (bold) "sans-serif-medium" else "sans-serif", Typeface.NORMAL)
    }

    private inner class Adapter : BaseAdapter() {
        override fun getCount() = items.size
        override fun getItem(i: Int) = items[i]
        override fun getItemId(i: Int) = i.toLong()
        override fun getView(i: Int, old: View?, parent: ViewGroup): View {
            val x = items[i]
            val r = old as? LinearLayout ?: LinearLayout(this@FilesActivity).also { r ->
                r.gravity = Gravity.CENTER_VERTICAL
                r.minimumHeight = dp(64)
                val icon = ImageView(this@FilesActivity)
                icon.scaleType = ImageView.ScaleType.CENTER
                icon.background = shape(P.tile2, 22)
                r.addView(icon, LinearLayout.LayoutParams(dp(44), dp(44)))
                val w = LinearLayout(this@FilesActivity)
                w.orientation = LinearLayout.VERTICAL
                w.addView(label("", 15f, P.ink, true).also { it.maxLines = 1; it.ellipsize = TextUtils.TruncateAt.MIDDLE })
                w.addView(label("", 13f, P.text2, false))
                r.addView(w, LinearLayout.LayoutParams(0, -2, 1f).also { it.marginStart = dp(14) })
            }
            val icon = r.getChildAt(0) as ImageView
            icon.setImageResource(if (x.dir) R.drawable.ic_folder else R.drawable.ic_file)
            icon.imageTintList = ColorStateList.valueOf(if (x.dir) P.ink else P.text2)
            val w = r.getChildAt(1) as LinearLayout
            (w.getChildAt(0) as TextView).text = x.name
            (w.getChildAt(1) as TextView).let { it.text = if (x.dir) "Folder" else about(x); it.visibility = if (x.dir && folder < 0) View.GONE else View.VISIBLE }
            return r
        }
    }
}
