package com.amr3d.stick

import android.annotation.SuppressLint
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.graphics.Typeface
import android.os.Bundle
import android.view.MotionEvent
import android.view.View

/** First screen: pick the gamepad or the wireless microphone. */
class HomeActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(HomeView(this) { which ->
            startActivity(Intent(this, if (which == 0) MainActivity::class.java else MicActivity::class.java))
        })
    }
}

@SuppressLint("ViewConstructor")
private class HomeView(ctx: Context, private val onPick: (Int) -> Unit) : View(ctx) {
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeCap = Paint.Cap.ROUND }
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply { textAlign = Paint.Align.CENTER; typeface = Typeface.DEFAULT_BOLD }
    private val cards = arrayOf(RectF(), RectF())
    private var down = -1
    private val accent = 0xFFF7941D.toInt()
    private val dark = 0xFF17233A.toInt()

    override fun onDraw(c: Canvas) {
        val w = width.toFloat()
        val h = height.toFloat()
        val cw = minOf(w * 0.34f, h * 0.62f)
        val gap = w * 0.06f
        val top = h * 0.27f
        cards[0].set(w / 2 - gap / 2 - cw, top, w / 2 - gap / 2, top + cw)
        cards[1].set(w / 2 + gap / 2, top, w / 2 + gap / 2 + cw, top + cw)

        text.color = 0xFFF2EDAE.toInt()
        text.textSize = h * 0.1f
        c.drawText("Amr3D stick", w / 2, h * 0.17f, text)
        text.color = 0xFF9A9A9A.toInt()
        text.textSize = h * 0.045f
        text.typeface = Typeface.DEFAULT
        c.drawText(context.getString(R.string.home_subtitle), w / 2, h * 0.225f, text)
        text.typeface = Typeface.DEFAULT_BOLD

        for (i in 0..1) {
            val r = cards[i]
            fill.color = if (down == i) 0xFF22314D.toInt() else dark
            c.drawRoundRect(r, r.width() * 0.08f, r.width() * 0.08f, fill)
            line.color = if (down == i) accent else 0xFF3B4A63.toInt()
            line.strokeWidth = r.width() * 0.012f
            c.drawRoundRect(r, r.width() * 0.08f, r.width() * 0.08f, line)
            val cx = r.centerX()
            val cy = r.centerY() - r.height() * 0.08f
            if (i == 0) gamepadIcon(c, cx, cy, r.width() * 0.26f) else micIcon(c, cx, cy, r.width() * 0.26f)
            text.color = 0xFFF2EDAE.toInt()
            text.textSize = r.height() * 0.1f
            c.drawText(context.getString(if (i == 0) R.string.home_gamepad else R.string.home_mic), cx, r.bottom - r.height() * 0.11f, text)
        }
    }

    private fun gamepadIcon(c: Canvas, cx: Float, cy: Float, s: Float) {
        fill.color = accent
        c.drawRoundRect(RectF(cx - s, cy - s * 0.55f, cx + s, cy + s * 0.55f), s * 0.5f, s * 0.5f, fill)
        fill.color = dark
        val a = s * 0.17f
        c.drawRect(cx - s * 0.55f - a, cy - a * 2.2f, cx - s * 0.55f + a, cy + a * 2.2f, fill)
        c.drawRect(cx - s * 0.55f - a * 2.2f, cy - a, cx - s * 0.55f + a * 2.2f, cy + a, fill)
        c.drawCircle(cx + s * 0.38f, cy - s * 0.17f, s * 0.13f, fill)
        c.drawCircle(cx + s * 0.62f, cy + s * 0.06f, s * 0.13f, fill)
    }

    private fun micIcon(c: Canvas, cx: Float, cy: Float, s: Float) {
        fill.color = accent
        c.drawRoundRect(RectF(cx - s * 0.28f, cy - s * 0.85f, cx + s * 0.28f, cy + s * 0.2f), s * 0.28f, s * 0.28f, fill)
        line.color = accent
        line.strokeWidth = s * 0.12f
        c.drawArc(RectF(cx - s * 0.55f, cy - s * 0.5f, cx + s * 0.55f, cy + s * 0.5f), 0f, 180f, false, line)
        c.drawLine(cx, cy + s * 0.5f, cx, cy + s * 0.8f, line)
        c.drawLine(cx - s * 0.3f, cy + s * 0.8f, cx + s * 0.3f, cy + s * 0.8f, line)
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                down = cards.indexOfFirst { it.contains(e.x, e.y) }
                invalidate()
            }
            MotionEvent.ACTION_UP -> {
                val hit = cards.indexOfFirst { it.contains(e.x, e.y) }
                if (hit >= 0 && hit == down) onPick(hit)
                down = -1
                invalidate()
            }
            MotionEvent.ACTION_CANCEL -> {
                down = -1
                invalidate()
            }
        }
        return true
    }
}
