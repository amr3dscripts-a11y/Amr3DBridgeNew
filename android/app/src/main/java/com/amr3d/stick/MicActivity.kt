package com.amr3d.stick

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.os.Bundle
import android.text.InputType
import android.view.MotionEvent
import android.view.View
import android.view.WindowManager
import android.widget.EditText
import android.widget.Toast

/** Wireless microphone screen: streams the phone mic to Amr3DBridge on the PC. */
class MicActivity : Activity(), MicStreamer.Callback {
    private val prefs by lazy { getSharedPreferences("amr3d", MODE_PRIVATE) }
    private lateinit var view: MicView
    private lateinit var streamer: MicStreamer

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        streamer = MicStreamer(prefs, this).also {
            it.setHost(prefs.getString("mic_ip", null))
            it.gainDb = prefs.getInt("mic_gain_db", 0).coerceIn(0, 24)
        }
        view = MicView(this)
        view.gainDb = streamer.gainDb
        view.onGain = { db ->
            streamer.gainDb = db
            prefs.edit().putInt("mic_gain_db", db).apply()
        }
        view.onToggleMute = {
            streamer.muted = !streamer.muted
            view.muted = streamer.muted
            view.invalidate()
        }
        view.onAskIp = { askIp() }
        setContentView(view)
    }

    override fun onStart() {
        super.onStart()
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
            begin()
        } else {
            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), 7)
        }
    }

    override fun onStop() {
        super.onStop() // Android blocks the microphone in the background, so streaming stops with the screen
        streamer.stop()
        view.connected = false
        view.level = 0f
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == 7 && grantResults.firstOrNull() == PackageManager.PERMISSION_GRANTED) begin()
        else {
            view.status = getString(R.string.mic_perm_needed)
            view.invalidate()
        }
    }

    private fun begin() {
        view.status = getString(R.string.mic_searching)
        view.muted = streamer.muted
        view.invalidate()
        if (!streamer.start()) {
            view.status = getString(R.string.mic_open_failed)
            view.invalidate()
        }
    }

    private fun askIp() {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_PHONE
            hint = "192.168.1.20"
            setText(prefs.getString("mic_ip", "") ?: "")
        }
        AlertDialog.Builder(this, android.R.style.Theme_Material_Dialog_Alert)
            .setTitle(R.string.menu_wifi_ip)
            .setView(input)
            .setPositiveButton(android.R.string.ok) { _, _ ->
                val ip = input.text.toString().trim()
                prefs.edit().putString("mic_ip", ip).apply()
                streamer.setHost(ip)
                Toast.makeText(this, if (ip.isEmpty()) R.string.menu_wifi_auto else R.string.status_connecting, Toast.LENGTH_SHORT).show()
            }
            .setNeutralButton(R.string.menu_wifi_auto) { _, _ ->
                prefs.edit().remove("mic_ip").apply()
                streamer.setHost(null)
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    override fun onStatus(connected: Boolean, host: String?) {
        runOnUiThread {
            view.connected = connected
            view.status = if (connected) getString(R.string.mic_connected, host ?: "") else getString(R.string.mic_searching)
            view.invalidate()
        }
    }

    override fun onLevel(level: Float) {
        runOnUiThread {
            view.level = maxOf(level, view.level * 0.75f)
            view.invalidate()
        }
    }
}

@SuppressLint("ViewConstructor")
private class MicView(ctx: Context) : View(ctx) {
    var status = ""
    var connected = false
    var muted = false
    var level = 0f
    var onToggleMute: (() -> Unit)? = null
    var onAskIp: (() -> Unit)? = null
    var gainDb = 0
    var onGain: ((Int) -> Unit)? = null
    private val sliderRect = RectF()
    private var dragging = false

    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND }
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply { textAlign = Paint.Align.CENTER; typeface = Typeface.DEFAULT_BOLD }
    private val ipRect = RectF()
    private var cx = 0f
    private var cy = 0f
    private var cr = 0f

    override fun onDraw(c: Canvas) {
        val w = width.toFloat()
        val h = height.toFloat()
        cx = w / 2
        cy = h * 0.47f
        cr = h * 0.2f
        val accent = if (muted) 0xFF64748B.toInt() else if (connected) 0xFF22C55E.toInt() else 0xFFF7941D.toInt()

        text.color = 0xFFF2EDAE.toInt()
        text.textSize = h * 0.075f
        c.drawText(context.getString(R.string.mic_title), cx, h * 0.12f, text)

        // level ring
        line.color = 0xFF1E293B.toInt()
        line.strokeWidth = cr * 0.16f
        c.drawCircle(cx, cy, cr * 1.28f, line)
        line.color = accent
        c.drawArc(RectF(cx - cr * 1.28f, cy - cr * 1.28f, cx + cr * 1.28f, cy + cr * 1.28f), -90f, 360f * level.coerceIn(0f, 1f), false, line)

        fill.color = 0xFF17233A.toInt()
        c.drawCircle(cx, cy, cr, fill)
        line.color = accent
        line.strokeWidth = cr * 0.05f
        c.drawCircle(cx, cy, cr, line)

        // mic glyph
        val s = cr * 0.55f
        fill.color = accent
        c.drawRoundRect(RectF(cx - s * 0.3f, cy - s * 0.95f, cx + s * 0.3f, cy + s * 0.2f), s * 0.3f, s * 0.3f, fill)
        line.strokeWidth = s * 0.12f
        c.drawArc(RectF(cx - s * 0.6f, cy - s * 0.55f, cx + s * 0.6f, cy + s * 0.55f), 0f, 180f, false, line)
        c.drawLine(cx, cy + s * 0.55f, cx, cy + s * 0.85f, line)
        c.drawLine(cx - s * 0.3f, cy + s * 0.85f, cx + s * 0.3f, cy + s * 0.85f, line)
        if (muted) {
            line.color = 0xFFFB7185.toInt()
            line.strokeWidth = s * 0.16f
            c.drawLine(cx - s * 0.8f, cy - s * 0.8f, cx + s * 0.8f, cy + s * 0.9f, line)
        }

        text.color = if (connected) 0xFF4ADE80.toInt() else 0xFFFBBF24.toInt()
        text.textSize = h * 0.055f
        c.drawText(status, cx, h * 0.8f, text)
        text.color = 0xFF9A9A9A.toInt()
        text.textSize = h * 0.04f
        text.typeface = Typeface.DEFAULT
        c.drawText(context.getString(if (muted) R.string.mic_tap_unmute else R.string.mic_tap_mute), cx, h * 0.87f, text)
        text.typeface = Typeface.DEFAULT_BOLD

        // sensitivity slider (0..24 dB)
        val sw = w * 0.4f
        sliderRect.set(h * 0.06f, h * 0.91f - 28f, h * 0.06f + sw, h * 0.91f + 28f)
        text.color = 0xFFCBD5E1.toInt()
        text.textSize = h * 0.04f
        text.textAlign = Paint.Align.LEFT
        c.drawText(context.getString(R.string.mic_gain, gainDb), sliderRect.left, h * 0.88f - 6f, text)
        text.textAlign = Paint.Align.CENTER
        line.color = 0xFF1E293B.toInt()
        line.strokeWidth = 10f
        c.drawLine(sliderRect.left, sliderRect.centerY(), sliderRect.right, sliderRect.centerY(), line)
        val kx = sliderRect.left + sw * gainDb / 24f
        line.color = accent
        c.drawLine(sliderRect.left, sliderRect.centerY(), kx, sliderRect.centerY(), line)
        fill.color = accent
        c.drawCircle(kx, sliderRect.centerY(), 20f, fill)

        // manual IP chip
        val cw = h * 0.28f
        val ch = h * 0.09f
        ipRect.set(w - cw - h * 0.04f, h - ch - h * 0.04f, w - h * 0.04f, h - h * 0.04f)
        fill.color = 0xFF17233A.toInt()
        c.drawRoundRect(ipRect, ch / 2, ch / 2, fill)
        text.color = 0xFFCBD5E1.toInt()
        text.textSize = ch * 0.45f
        c.drawText("IP", ipRect.centerX(), ipRect.centerY() + ch * 0.16f, text)
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (e.actionMasked == MotionEvent.ACTION_DOWN && sliderRect.contains(e.x, e.y)) dragging = true
        if (dragging && (e.actionMasked == MotionEvent.ACTION_DOWN || e.actionMasked == MotionEvent.ACTION_MOVE)) {
            val db = (((e.x - sliderRect.left) / sliderRect.width()) * 24f).toInt().coerceIn(0, 24)
            if (db != gainDb) {
                gainDb = db
                onGain?.invoke(db)
                invalidate()
            }
            return true
        }
        if (e.actionMasked == MotionEvent.ACTION_UP || e.actionMasked == MotionEvent.ACTION_CANCEL) {
            if (dragging) {
                dragging = false
                return true
            }
        }
        if (e.actionMasked == MotionEvent.ACTION_UP) {
            when {
                ipRect.contains(e.x, e.y) -> onAskIp?.invoke()
                Math.hypot((e.x - cx).toDouble(), (e.y - cy).toDouble()) <= cr * 1.3 -> onToggleMute?.invoke()
            }
        }
        return true
    }
}
