package com.amr3d.stick

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper

/**
 * Shows a silent ongoing notification whose channel light colour is the player colour,
 * so phones that have a notification LED glow in that colour. Phones without an LED simply ignore it.
 * Channel settings cannot be changed after creation, so each colour gets its own channel;
 * updates are debounced because the bridge sends a stream of values while its colour sliders move.
 */
class LedNotifier(private val ctx: Context) {
    private val nm = ctx.getSystemService(NotificationManager::class.java)
    private val ui = Handler(Looper.getMainLooper())
    private var channelId: String? = null
    private var pending = 0
    private var shown = false
    private var current = -1

    private val apply = Runnable { post(pending) }

    fun show(color: Int) {
        // The bridge repeats the colour every 500 ms over Wi-Fi: ignore repeats of what is already showing.
        if (shown && (color and 0xFFFFFF) == current) {
            ui.removeCallbacks(apply)
            return
        }
        pending = color
        ui.removeCallbacks(apply)
        ui.postDelayed(apply, if (shown) 400L else 0L)
    }

    fun hide() {
        ui.removeCallbacks(apply)
        nm.cancel(NOTIFICATION_ID)
        channelId?.let { nm.deleteNotificationChannel(it) }
        channelId = null
        shown = false
        current = -1
    }

    private fun post(color: Int) {
        if (Build.VERSION.SDK_INT >= 33 &&
            ctx.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return

        val argb = color or 0xFF000000.toInt()
        val id = "led_%06X".format(color and 0xFFFFFF)
        val old = channelId
        if (id != old) {
            val ch = NotificationChannel(id, ctx.getString(R.string.led_channel), NotificationManager.IMPORTANCE_LOW).apply {
                enableLights(true)
                lightColor = argb
                enableVibration(false)
                setSound(null, null)
                setShowBadge(false)
            }
            nm.createNotificationChannel(ch)
            channelId = id
        }

        val n = Notification.Builder(ctx, id)
            .setSmallIcon(R.drawable.ic_stat_pad)
            .setContentTitle(ctx.getString(R.string.app_name))
            .setContentText(ctx.getString(R.string.led_text))
            .setColor(argb)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .build()
        nm.notify(NOTIFICATION_ID, n)
        shown = true
        current = color and 0xFFFFFF
        if (old != null && old != id) nm.deleteNotificationChannel(old)
    }

    private companion object {
        const val NOTIFICATION_ID = 7
    }
}
