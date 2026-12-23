package com.amr3d.stick

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.app.AlertDialog
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothClass
import android.bluetooth.BluetoothManager
import android.content.BroadcastReceiver
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.text.InputType
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.widget.CheckBox
import android.widget.EditText
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.SeekBar
import android.widget.TextView
import android.widget.Toast
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import com.google.zxing.BarcodeFormat
import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.QRCodeWriter
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel

@SuppressLint("MissingPermission")
class MainActivity : Activity(), HidController.Listener {

    private lateinit var pad: GamepadView
    private lateinit var hid: HidController
    private lateinit var wifi: WifiController
    private lateinit var link: Link
    private var wifiMode = false
    private val store by lazy { LayoutStore(prefs) }
    private val prefs by lazy { getSharedPreferences("amr3d", MODE_PRIVATE) }

    private var player = 1
    private var autoTried = false
    private var askedToEnable = false

    private val led by lazy { LedNotifier(this) }
    private var ledOn = true
    private var lastLight: Int? = null
    private var askedNotif = false

    private val wifiListener = object : HidController.Listener {
        override fun onState(state: HidController.State, hostName: String?) {
            if (wifiMode) runOnUiThread { applyState(state, hostName) }
        }

        override fun onLight(rgb: Int) {
            if (wifiMode) handleLight(rgb)
        }
    }

    private val btReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            val i = intent ?: return
            if (wifiMode || i.action != BluetoothAdapter.ACTION_STATE_CHANGED) return
            when (i.getIntExtra(BluetoothAdapter.EXTRA_STATE, -1)) {
                BluetoothAdapter.STATE_ON -> startHid()
                BluetoothAdapter.STATE_TURNING_OFF, BluetoothAdapter.STATE_OFF -> {
                    hid.stop()
                    applyState(HidController.State.BT_OFF, null)
                }
            }
        }
    }

    // ------------------------------------------------------------------ lifecycle

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        player = prefs.getInt("player", 1).coerceIn(1, 4)
        ledOn = prefs.getBoolean("led", true)
        pad = GamepadView(this).apply {
            player = this@MainActivity.player
            haptics = prefs.getBoolean("haptics", true)
            passthrough = prefs.getBoolean("passthrough", false)
        }
        // layouts saved by the previous version (a single unnamed layout) become "User 1"
        val legacy = prefs.getString("layout", null)
        if (!legacy.isNullOrBlank() && store.names().isEmpty()) {
            val n = getString(R.string.profile_default_name, 1)
            store.put(n, legacy)
            store.active = n
        }
        if (legacy != null) prefs.edit().remove("layout").apply()
        applyActiveLayout()
        setContentView(pad)

        wifiMode = prefs.getString("transport", "bt") == "wifi"
        hid = HidController(this, this).also { it.playerNumber = player }
        wifi = WifiController(this, prefs, wifiListener).also { c -> c.setHost(prefs.getString("wifi_ip", null)) }
        link = if (wifiMode) wifi else hid
        pad.onReport = { link.submit(it) }
        pad.onMenu = { showMenu() }
        pad.onItemTap = { showItemDialog(it) }
        pad.onModeChanged = { pass ->
            prefs.edit().putBoolean("passthrough", pass).apply()
            Toast.makeText(this, if (pass) R.string.mode_gamepad else R.string.mode_xbox, Toast.LENGTH_SHORT).show()
        }
        pad.resend() // send the saved mode flag with the first report

        applyState(HidController.State.STARTING, null)
        ensurePermissionsThenStart()
    }

    override fun onStart() {
        super.onStart()
        val filter = IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED)
        if (Build.VERSION.SDK_INT >= 33) {
            registerReceiver(btReceiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            registerReceiver(btReceiver, filter)
        }
    }

    override fun onStop() {
        super.onStop()
        try {
            unregisterReceiver(btReceiver)
        } catch (_: IllegalArgumentException) {
        }
    }

    override fun onPause() {
        super.onPause()
        pad.releaseAll()
    }

    override fun onDestroy() {
        led.hide()
        hid.release()
        wifi.release()
        super.onDestroy()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) goImmersive()
    }

    @Suppress("DEPRECATION")
    private fun goImmersive() {
        if (Build.VERSION.SDK_INT >= 30) {
            window.insetsController?.let {
                it.hide(WindowInsets.Type.systemBars())
                it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            window.decorView.systemUiVisibility = (View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                    or View.SYSTEM_UI_FLAG_FULLSCREEN
                    or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                    or View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                    or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                    or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION)
        }
    }

    // ------------------------------------------------------------------ permissions / start

    private fun ensurePermissionsThenStart() {
        if (wifiMode) {
            wifi.start()
            askNotificationPermission()
            return
        }
        val needed = if (Build.VERSION.SDK_INT >= 31) {
            arrayOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_ADVERTISE)
        } else {
            emptyArray()
        }
        val missing = needed.filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        if (missing.isEmpty()) startHid() else requestPermissions(missing.toTypedArray(), 1)
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode != 1) {
            // notification permission (code 2): LED glow only, nothing else depends on it
            if (grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) syncLed()
            return
        }
        if (grantResults.isNotEmpty() && grantResults.all { it == PackageManager.PERMISSION_GRANTED }) {
            startHid()
        } else {
            Toast.makeText(this, R.string.perm_needed, Toast.LENGTH_LONG).show()
        }
    }

    private fun startHid() {
        val adapter = (getSystemService(BLUETOOTH_SERVICE) as? BluetoothManager)?.adapter
        if (adapter != null && !adapter.isEnabled && !askedToEnable) {
            askedToEnable = true
            startActivity(Intent(BluetoothAdapter.ACTION_REQUEST_ENABLE))
        }
        hid.start()
        askNotificationPermission()
    }

    private fun askNotificationPermission() {
        if (Build.VERSION.SDK_INT >= 33 && ledOn && !askedNotif &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            askedNotif = true
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 2)
        }
    }

    // ------------------------------------------------------------------ state from HidController

    override fun onState(state: HidController.State, hostName: String?) {
        if (!wifiMode) runOnUiThread { applyState(state, hostName) }
    }

    override fun onLight(rgb: Int) {
        if (!wifiMode) handleLight(rgb)
    }

    private fun handleLight(rgb: Int) {
        runOnUiThread {
            lastLight = rgb
            pad.barColor = rgb
            if (pad.connected) syncLed()
        }
    }

    /** Mirrors the bridge's player colour on the notification LED (phones that have one). */
    private fun syncLed() {
        val c = lastLight
        if (ledOn && c != null && pad.connected) led.show(c)
    }

    private fun applyState(state: HidController.State, host: String?) {
        pad.connected = state == HidController.State.CONNECTED
        pad.statusColor = when (state) {
            HidController.State.CONNECTED -> 0xFF22C55E.toInt()
            HidController.State.READY, HidController.State.CONNECTING -> 0xFFF59E0B.toInt()
            else -> 0xFFEF4444.toInt()
        }
        pad.statusText = when (state) {
            HidController.State.UNSUPPORTED -> getString(R.string.status_unsupported)
            HidController.State.BT_OFF -> getString(R.string.status_bt_off)
            HidController.State.STARTING -> getString(R.string.status_starting)
            HidController.State.READY -> getString(if (wifiMode) R.string.status_wifi_search else R.string.status_ready)
            HidController.State.CONNECTING -> getString(R.string.status_connecting)
            HidController.State.CONNECTED -> getString(R.string.status_connected, host ?: "")
        }

        if (state == HidController.State.CONNECTED) {
            if (!wifiMode) hid.hostAddress()?.let { prefs.edit().putString("last_host", it).apply() }
            pad.resend() // make sure a fresh host sees the current mode right away
            syncLed()
        } else {
            lastLight = null
            pad.barColor = null
            led.hide()
        }
        if (!wifiMode && state == HidController.State.READY && !autoTried) {
            autoTried = true
            prefs.getString("last_host", null)?.let { hid.connectByAddress(it) }
        }
    }

    // ------------------------------------------------------------------ menu

    private fun dialog() = AlertDialog.Builder(this, android.R.style.Theme_Material_Dialog_Alert)

    private fun showMenu() {
        if (pad.editMode) {
            showEditMenu()
            return
        }
        val labels = ArrayList<String>()
        val actions = ArrayList<() -> Unit>()
        fun add(label: String, action: () -> Unit) {
            labels.add(label)
            actions.add(action)
        }

        add(getString(if (wifiMode) R.string.menu_use_bt else R.string.menu_use_wifi)) { switchLink(!wifiMode) }
        if (wifiMode) {
            add(getString(R.string.menu_wifi_ip)) { askWifiIp() }
            add(getString(R.string.menu_wifi_auto)) {
                prefs.edit().remove("wifi_ip").apply()
                wifi.setHost(null)
            }
        } else {
            add(getString(R.string.menu_connect)) { pickHost() }
            add(getString(R.string.menu_disconnect)) { hid.disconnect() }
            add(getString(R.string.menu_discoverable)) { makeDiscoverable() }
            add(getString(R.string.menu_rename, player)) { renameBluetooth() }
            add(getString(R.string.menu_bt_settings)) { startActivity(Intent(Settings.ACTION_BLUETOOTH_SETTINGS)) }
        }
        add(getString(R.string.menu_player, player)) { cyclePlayer() }
        add(getString(if (pad.haptics) R.string.menu_haptics_on else R.string.menu_haptics_off)) { toggleHaptics() }
        add(getString(if (ledOn) R.string.menu_led_on else R.string.menu_led_off)) { toggleLed() }
        add(getString(R.string.menu_layouts, store.active ?: getString(R.string.layout_default))) { showLayoutPicker() }
        add(getString(R.string.menu_edit_layout)) { startEdit() }
        if (store.names().isNotEmpty()) {
            add(getString(R.string.menu_share_layout)) { showShareLayout() }
            add(getString(R.string.menu_delete_layout)) { showDeleteLayout() }
        }
        add(getString(R.string.menu_scan_layout)) { scanLayoutQr() }
        add(getString(R.string.menu_import_layout)) { showImportLayout() }

        dialog()
            .setTitle(pad.statusText)
            .setItems(labels.toTypedArray()) { _, which -> actions[which]() }
            .show()
    }

    private var layoutBackup = ""

    private fun startEdit() {
        layoutBackup = pad.exportLayout()
        pad.editHint = getString(R.string.edit_hint)
        pad.editMode = true
        Toast.makeText(this, R.string.edit_hint_long, Toast.LENGTH_LONG).show()
    }

    private fun applyActiveLayout() {
        pad.importLayout(store.active?.let { store.get(it) })
    }

    private fun freshName() = getString(R.string.profile_default_name, store.names().size + 1)

    private fun showLayoutPicker() {
        val names = store.names()
        val labels = ArrayList<String>()
        labels.add((if (store.active == null) "✓ " else "") + getString(R.string.layout_default))
        for (n in names) labels.add((if (n == store.active) "✓ " else "") + n)
        dialog()
            .setTitle(R.string.layout_pick_title)
            .setItems(labels.toTypedArray()) { _, which ->
                store.active = if (which == 0) null else names[which - 1]
                applyActiveLayout()
            }
            .show()
    }

    private fun showShareLayout() {
        val names = store.names()
        if (names.isEmpty()) return
        dialog()
            .setTitle(R.string.menu_share_layout)
            .setItems(names.toTypedArray()) { _, which -> showLayoutQr(names[which]) }
            .show()
    }

    private fun shareCode(name: String) =
        SHARE_PREFIX + name.replace("|", " ") + "|" + (store.get(name) ?: "")

    /** QR code on screen: the other phone scans it with "Scan a layout QR". */
    private fun showLayoutQr(name: String) {
        val code = shareCode(name)
        val bmp = try {
            val hints = mapOf(
                EncodeHintType.ERROR_CORRECTION to ErrorCorrectionLevel.L,
                EncodeHintType.CHARACTER_SET to "UTF-8",
                EncodeHintType.MARGIN to 2
            )
            val size = 640
            val m = QRCodeWriter().encode(code, BarcodeFormat.QR_CODE, size, size, hints)
            val px = IntArray(size * size)
            for (y in 0 until size) for (x in 0 until size) px[y * size + x] = if (m.get(x, y)) 0xFF000000.toInt() else 0xFFFFFFFF.toInt()
            Bitmap.createBitmap(px, size, size, Bitmap.Config.ARGB_8888)
        } catch (_: Exception) {
            null
        }
        if (bmp == null) {
            Toast.makeText(this, R.string.qr_failed, Toast.LENGTH_LONG).show()
            return
        }
        val img = ImageView(this).apply {
            setImageBitmap(bmp)
            setBackgroundColor(0xFFFFFFFF.toInt())
            adjustViewBounds = true
        }
        val side = (resources.displayMetrics.heightPixels * 0.6f).toInt()
        val box = LinearLayout(this).apply {
            gravity = android.view.Gravity.CENTER
            addView(img, LinearLayout.LayoutParams(side, side))
        }
        dialog()
            .setTitle(getString(R.string.qr_title, name))
            .setView(box)
            .setPositiveButton(android.R.string.ok, null)
            .setNeutralButton(R.string.share_as_text) { _, _ ->
                val send = Intent(Intent.ACTION_SEND).apply {
                    type = "text/plain"
                    putExtra(Intent.EXTRA_TEXT, code)
                }
                startActivity(Intent.createChooser(send, getString(R.string.menu_share_layout)))
            }
            .show()
    }

    private fun scanLayoutQr() {
        val opts = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
        GmsBarcodeScanning.getClient(this, opts).startScan()
            .addOnSuccessListener { code ->
                if (!importCode(code.rawValue ?: "")) Toast.makeText(this, R.string.import_bad, Toast.LENGTH_LONG).show()
            }
            .addOnFailureListener {
                Toast.makeText(this, R.string.scan_failed, Toast.LENGTH_LONG).show()
            }
    }

    /** Saves a shared layout code under its name (numbered if taken) and switches to it. */
    private fun importCode(text: String): Boolean {
        val at = text.indexOf(SHARE_PREFIX)
        if (at < 0) return false
        val parts = text.substring(at + SHARE_PREFIX.length).trim().split("|")
        val layout = parts.getOrNull(1)?.trim()
        if (parts.size != 2 || layout == null || !LAYOUT_CHARS.matches(layout)) return false
        val base = parts[0].trim().ifEmpty { freshName() }
        var name = base
        var i = 2
        while (name in store.names()) name = "$base ${i++}"
        store.put(name, layout)
        store.active = name
        applyActiveLayout()
        Toast.makeText(this, getString(R.string.layout_saved, name), Toast.LENGTH_SHORT).show()
        return true
    }

    private fun showImportLayout() {
        val clip = try {
            getSystemService(ClipboardManager::class.java).primaryClip?.getItemAt(0)?.text?.toString()
        } catch (_: Exception) {
            null
        }
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE
            hint = getString(R.string.import_hint)
            if (clip != null && clip.contains(SHARE_PREFIX)) setText(clip.trim())
        }
        dialog()
            .setTitle(R.string.menu_import_layout)
            .setView(input)
            .setPositiveButton(android.R.string.ok) { _, _ ->
                if (!importCode(input.text.toString())) Toast.makeText(this, R.string.import_bad, Toast.LENGTH_LONG).show()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun showDeleteLayout() {
        val names = store.names()
        if (names.isEmpty()) return
        dialog()
            .setTitle(R.string.menu_delete_layout)
            .setItems(names.toTypedArray()) { _, which ->
                val n = names[which]
                store.remove(n)
                if (store.active == n) {
                    store.active = null
                    applyActiveLayout()
                }
                Toast.makeText(this, getString(R.string.layout_deleted, n), Toast.LENGTH_SHORT).show()
            }
            .show()
    }

    private fun askLayoutName(default: String, onName: (String) -> Unit) {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_TEXT
            setText(default)
            selectAll()
        }
        dialog()
            .setTitle(R.string.profile_name_title)
            .setView(input)
            .setPositiveButton(android.R.string.ok) { _, _ ->
                val n = input.text.toString().trim()
                if (n.isNotEmpty()) onName(n)
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun commitLayout(name: String) {
        store.put(name, pad.exportLayout())
        store.active = name
        pad.editMode = false
        Toast.makeText(this, getString(R.string.layout_saved, name), Toast.LENGTH_SHORT).show()
    }

    private fun showEditMenu() {
        val items = arrayOf(
            getString(R.string.edit_save),
            getString(R.string.edit_save_as),
            getString(R.string.edit_reset),
            getString(R.string.edit_cancel)
        )
        dialog()
            .setTitle(R.string.edit_title)
            .setItems(items) { _, which ->
                when (which) {
                    0 -> {
                        val a = store.active
                        if (a != null) commitLayout(a) else askLayoutName(freshName()) { commitLayout(it) }
                    }
                    1 -> askLayoutName(freshName()) { commitLayout(it) }
                    2 -> pad.resetLayout()
                    3 -> {
                        pad.importLayout(layoutBackup)
                        pad.editMode = false
                    }
                }
            }
            .show()
    }

    private fun itemTitle(id: String): String = when (id) {
        "face" -> getString(R.string.item_face)
        "l1" -> "L1"
        "r1" -> "R1"
        "l2" -> "L2"
        "r2" -> "R2"
        "share" -> "SHARE"
        "options" -> "OPTIONS"
        "l3" -> "L3"
        "r3" -> "R3"
        "home" -> "HOME"
        "touchpad" -> getString(R.string.item_touchpad)
        "lstick" -> getString(R.string.item_lstick)
        "rstick" -> getString(R.string.item_rstick)
        "dpad" -> getString(R.string.item_dpad)
        "mode" -> getString(R.string.item_mode)
        else -> id
    }

    /** Tap on a control in edit mode: size slider, show/hide, reset. Changes show live behind the dialog. */
    private fun showItemDialog(id: String) {
        val pct = (pad.itemScale(id) * 100).toInt().coerceIn(50, 200)
        val label = TextView(this).apply { text = getString(R.string.item_size, pct) }
        val seek = SeekBar(this).apply {
            max = 150
            progress = pct - 50
            setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(sb: SeekBar?, p: Int, fromUser: Boolean) {
                    val v = p + 50
                    label.text = getString(R.string.item_size, v)
                    pad.setItemScale(id, v / 100f)
                }

                override fun onStartTrackingTouch(sb: SeekBar?) {}
                override fun onStopTrackingTouch(sb: SeekBar?) {}
            })
        }
        val enabled = CheckBox(this).apply {
            text = getString(R.string.item_enabled)
            isChecked = pad.itemEnabled(id)
            setOnCheckedChangeListener { _, on -> pad.setItemEnabled(id, on) }
        }
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(56, 24, 56, 0)
            addView(label)
            addView(seek)
            addView(enabled)
        }
        dialog()
            .setTitle(itemTitle(id))
            .setView(box)
            .setPositiveButton(android.R.string.ok, null)
            .setNeutralButton(R.string.item_reset) { _, _ -> pad.resetItem(id) }
            .show()
    }

    private fun switchLink(toWifi: Boolean) {
        if (toWifi == wifiMode) return
        link.stop()
        wifiMode = toWifi
        prefs.edit().putString("transport", if (toWifi) "wifi" else "bt").apply()
        link = if (toWifi) wifi else hid
        autoTried = false
        lastLight = null
        pad.barColor = null
        led.hide()
        applyState(HidController.State.STARTING, null)
        ensurePermissionsThenStart()
        pad.resend()
    }

    private fun askWifiIp() {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI
            hint = "192.168.1.10"
            setText(prefs.getString("wifi_ip", "") ?: "")
        }
        dialog()
            .setTitle(R.string.menu_wifi_ip)
            .setView(input)
            .setPositiveButton(android.R.string.ok) { _, _ ->
                val ip = input.text.toString().trim()
                if (ip.isEmpty()) {
                    prefs.edit().remove("wifi_ip").apply()
                    wifi.setHost(null)
                } else {
                    prefs.edit().putString("wifi_ip", ip).apply()
                    wifi.setHost(ip)
                }
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun pickHost() {
        val devices = hid.pairedDevices().sortedByDescending {
            it.bluetoothClass?.majorDeviceClass == BluetoothClass.Device.Major.COMPUTER
        }
        if (devices.isEmpty()) {
            Toast.makeText(this, R.string.no_paired, Toast.LENGTH_LONG).show()
            return
        }
        val names = devices.map { it.name ?: it.address }.toTypedArray()
        dialog()
            .setTitle(R.string.pick_pc)
            .setItems(names) { _, i -> hid.connect(devices[i]) }
            .show()
    }

    private fun makeDiscoverable() {
        val intent = Intent(BluetoothAdapter.ACTION_REQUEST_DISCOVERABLE)
            .putExtra(BluetoothAdapter.EXTRA_DISCOVERABLE_DURATION, 120)
        startActivity(intent)
    }

    private fun cyclePlayer() {
        player = player % 4 + 1
        prefs.edit().putInt("player", player).apply()
        pad.player = player
        hid.setPlayer(player)
    }

    private fun renameBluetooth() {
        val name = "Amr3D stick P$player"
        val adapter = (getSystemService(BLUETOOTH_SERVICE) as? BluetoothManager)?.adapter
        val ok = try {
            adapter?.setName(name) == true
        } catch (_: SecurityException) {
            false
        }
        val msg = if (ok) getString(R.string.renamed, name) else getString(R.string.rename_failed)
        Toast.makeText(this, msg, Toast.LENGTH_LONG).show()
    }

    private fun toggleLed() {
        ledOn = !ledOn
        prefs.edit().putBoolean("led", ledOn).apply()
        if (ledOn) {
            askNotificationPermission()
            syncLed()
        } else {
            led.hide()
        }
    }

    private fun toggleHaptics() {
        pad.haptics = !pad.haptics
        prefs.edit().putBoolean("haptics", pad.haptics).apply()
    }

    private companion object {
        const val SHARE_PREFIX = "A3DLAYOUT1|"
        val LAYOUT_CHARS = Regex("[A-Za-z0-9_:;,.\\-]*")
    }
}
