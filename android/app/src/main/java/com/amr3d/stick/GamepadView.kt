package com.amr3d.stick

import android.content.Context
import android.graphics.Canvas
import android.graphics.DashPathEffect
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PointF
import android.graphics.RectF
import android.graphics.Typeface
import android.util.AttributeSet
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.ViewConfiguration
import android.view.View
import android.view.WindowInsets
import kotlin.math.atan2
import kotlin.math.hypot
import kotlin.math.roundToInt

/**
 * Full-screen landscape gamepad drawn on a Canvas with true multi-touch.
 * Produces a 9-byte report (see [GamepadDescriptor]) whenever the state changes.
 */
class GamepadView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null
) : View(context, attrs) {

    var onReport: ((ByteArray) -> Unit)? = null
    var onMenu: (() -> Unit)? = null
    var haptics = true

    /** true = plain gamepad (the PC bridge does not convert); false = the bridge converts to Xbox 360. */
    var passthrough = false
    var onModeChanged: ((Boolean) -> Unit)? = null

    /**
     * Layout editing: drag any control around. Offsets are kept as fractions of the usable
     * width/height (so they survive rotation and different screens); the activity saves them.
     */
    var editMode = false
        set(value) {
            field = value
            if (value) releaseAll()
            dragId = null
            dragPointer = -1
            invalidate()
        }
    var editHint = ""
    private val offsets = HashMap<String, FloatArray>()
    private val base = HashMap<String, PointF>()
    private var dragId: String? = null
    private var dragPointer = -1
    private var lastX = 0f
    private var lastY = 0f
    private var downX = 0f
    private var downY = 0f
    private var dragMoved = false
    private val disabled = HashSet<String>()
    private val touchSlop = ViewConfiguration.get(context).scaledTouchSlop.toFloat()

    /** In edit mode: a control was tapped (not dragged). The activity shows its size / visibility dialog. */
    var onItemTap: ((String) -> Unit)? = null

    /** LED colour sent by the PC bridge (0xAARRGGBB). null = use the player colour. */
    var barColor: Int? = null
        set(value) {
            field = value
            invalidate()
        }

    var player = 1
        set(value) {
            field = value
            invalidate()
        }
    var connected = false
        set(value) {
            field = value
            invalidate()
        }
    var statusText = ""
        set(value) {
            field = value
            invalidate()
        }
    var statusColor = 0xFF94A3B8.toInt()
        set(value) {
            field = value
            invalidate()
        }

    // ------------------------------------------------------------------ model

    private enum class Kind { FACE, ROUND, RECT, PAD }

    private class Key(val bit: Int, val label: String, val kind: Kind, val symbol: Char = ' ') {
        val rect = RectF()
        var cx = 0f
        var cy = 0f
        var r = 0f
        var down = false

        fun round(x: Float, y: Float, radius: Float) {
            cx = x
            cy = y
            r = radius
        }

        fun contains(x: Float, y: Float, slop: Float): Boolean =
            when (kind) {
                Kind.FACE, Kind.ROUND -> hypot(x - cx, y - cy) <= r + slop
                else -> x >= rect.left - slop && x <= rect.right + slop &&
                        y >= rect.top - slop && y <= rect.bottom + slop
            }
    }

    private class Stick {
        var cx = 0f
        var cy = 0f
        var baseR = 0f
        var pointer = -1
        var vx = 0f
        var vy = 0f
        val travel get() = baseR * 0.75f

        fun moveTo(x: Float, y: Float) {
            val t = travel
            if (t <= 0f) return
            var dx = (x - cx) / t
            var dy = (y - cy) / t
            val len = hypot(dx, dy)
            if (len > 1f) {
                dx /= len
                dy /= len
            }
            vx = dx
            vy = dy
        }
    }

    private val triangle = Key(GamepadDescriptor.BTN_TRIANGLE, "", Kind.FACE, 'T')
    private val circle = Key(GamepadDescriptor.BTN_CIRCLE, "", Kind.FACE, 'O')
    private val cross = Key(GamepadDescriptor.BTN_CROSS, "", Kind.FACE, 'X')
    private val square = Key(GamepadDescriptor.BTN_SQUARE, "", Kind.FACE, 'S')
    private val l1 = Key(GamepadDescriptor.BTN_L1, "L1", Kind.RECT)
    private val r1 = Key(GamepadDescriptor.BTN_R1, "R1", Kind.RECT)
    private val l2 = Key(GamepadDescriptor.BTN_L2, "L2", Kind.RECT)
    private val r2 = Key(GamepadDescriptor.BTN_R2, "R2", Kind.RECT)
    private val share = Key(GamepadDescriptor.BTN_SHARE, "SHARE", Kind.RECT)
    private val options = Key(GamepadDescriptor.BTN_OPTIONS, "OPTIONS", Kind.RECT)
    private val l3 = Key(GamepadDescriptor.BTN_L3, "L3", Kind.ROUND)
    private val r3 = Key(GamepadDescriptor.BTN_R3, "R3", Kind.ROUND)
    private val home = Key(GamepadDescriptor.BTN_HOME, "HOME", Kind.ROUND)
    private val touchpad = Key(GamepadDescriptor.BTN_TOUCHPAD, "", Kind.PAD)

    private val keys = listOf(
        triangle, circle, cross, square, l1, r1, l2, r2,
        share, options, l3, r3, home, touchpad
    )

    private val keyIds: Map<String, Key> = linkedMapOf(
        "triangle" to triangle, "circle" to circle, "cross" to cross, "square" to square,
        "l1" to l1, "r1" to r1, "l2" to l2, "r2" to r2,
        "share" to share, "options" to options, "l3" to l3, "r3" to r3,
        "home" to home, "touchpad" to touchpad
    )
    private val keyIdList = keyIds.keys.toList() // same order as `keys`

    /** The four face buttons are one group in the layout editor: they move, resize and hide together. */
    private val faceIds = setOf("triangle", "circle", "cross", "square")
    private val keyGroup = keyIdList.map { if (it in faceIds) "face" else it }

    private val leftStick = Stick()
    private val rightStick = Stick()
    private val sticks = listOf(leftStick, rightStick)

    private var hat = GamepadDescriptor.HAT_NEUTRAL
    private var dpadCx = 0f
    private var dpadCy = 0f
    private var dpadR = 0f
    private val dpadPath = Path()

    private var menuCx = 0f
    private var menuCy = 0f
    private var menuR = 0f
    private var menuPointer = -1

    private val modeRect = RectF()
    private var modePointer = -1

    // usable area (inside display cutouts)
    private var cutL = 0
    private var cutT = 0
    private var cutR = 0
    private var cutB = 0
    private var rx = 0f
    private var ry = 0f
    private var rw = 0f
    private var rh = 0f

    private var lastReport = ByteArray(0)

    // ------------------------------------------------------------------ paints

    private val fill = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.FILL }
    private val stroke = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
        strokeJoin = Paint.Join.ROUND
    }
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        textAlign = Paint.Align.CENTER
        typeface = Typeface.DEFAULT_BOLD
    }
    private val tmpPath = Path()
    private val tmpRect = RectF()
    private val dash = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 3f
        pathEffect = DashPathEffect(floatArrayOf(14f, 10f), 0f)
    }

    private companion object {
        const val BG = 0xFF0B1220.toInt()
        const val KEY_UP = 0xFF1B2433.toInt()
        const val KEY_DOWN = 0xFF3B4A63.toInt()
        const val EDGE = 0xFF475569.toInt()
        const val LABEL = 0xFFCBD5E1.toInt()
        const val LABEL_DIM = 0xFF64748B.toInt()
        const val ACTIVE = 0xFFE2E8F0.toInt()
        val PLAYER_COLORS = intArrayOf(0xFF3B82F6.toInt(), 0xFFEF4444.toInt(), 0xFF22C55E.toInt(), 0xFFEC4899.toInt())
    }

    // ------------------------------------------------------------------ layout

    override fun onApplyWindowInsets(insets: WindowInsets): WindowInsets {
        val cut = insets.displayCutout
        cutL = cut?.safeInsetLeft ?: 0
        cutT = cut?.safeInsetTop ?: 0
        cutR = cut?.safeInsetRight ?: 0
        cutB = cut?.safeInsetBottom ?: 0
        layoutControls()
        invalidate()
        return insets
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        super.onSizeChanged(w, h, oldw, oldh)
        layoutControls()
    }

    private fun layoutControls() {
        if (width <= 0 || height <= 0) return
        rx = cutL.toFloat()
        ry = cutT.toFloat()
        rw = (width - cutL - cutR).toFloat()
        rh = (height - cutT - cutB).toFloat()
        val h = rh
        val midX = rx + rw / 2f

        // D-pad (left) and face buttons (right)
        dpadCx = rx + 0.19f * rw
        dpadCy = ry + 0.50f * h
        dpadR = 0.21f * h
        val arm = dpadR * 0.30f
        val corner = arm * 0.6f
        val horizontal = Path().apply {
            addRoundRect(RectF(dpadCx - dpadR, dpadCy - arm, dpadCx + dpadR, dpadCy + arm), corner, corner, Path.Direction.CW)
        }
        val vertical = Path().apply {
            addRoundRect(RectF(dpadCx - arm, dpadCy - dpadR, dpadCx + arm, dpadCy + dpadR), corner, corner, Path.Direction.CW)
        }
        dpadPath.rewind()
        dpadPath.op(horizontal, vertical, Path.Op.UNION)

        val fcx = rx + 0.81f * rw
        val fcy = ry + 0.50f * h
        val fo = 0.165f * h
        val fr = 0.088f * h
        triangle.round(fcx, fcy - fo, fr)
        cross.round(fcx, fcy + fo, fr)
        square.round(fcx - fo, fcy, fr)
        circle.round(fcx + fo, fcy, fr)

        // Sticks
        val stickY = ry + 0.78f * h
        val stickDx = 0.27f * h
        leftStick.cx = midX - stickDx
        leftStick.cy = stickY
        leftStick.baseR = 0.17f * h
        rightStick.cx = midX + stickDx
        rightStick.cy = stickY
        rightStick.baseR = 0.17f * h
        l3.round(leftStick.cx - 0.25f * h, ry + 0.90f * h, 0.05f * h)
        r3.round(rightStick.cx + 0.25f * h, ry + 0.90f * h, 0.05f * h)

        // Shoulder buttons
        val m = 0.03f * rw
        val sw = 0.28f * h
        val sh = 0.12f * h
        l2.rect.set(rx + m, ry + 0.02f * h, rx + m + sw, ry + 0.02f * h + sh)
        l1.rect.set(rx + m, ry + 0.16f * h, rx + m + sw, ry + 0.16f * h + sh)
        r2.rect.set(rx + rw - m - sw, ry + 0.02f * h, rx + rw - m, ry + 0.02f * h + sh)
        r1.rect.set(rx + rw - m - sw, ry + 0.16f * h, rx + rw - m, ry + 0.16f * h + sh)

        // Touchpad, share, options, home, menu
        val tw = 0.30f * rw
        val th = 0.26f * h
        val tTop = ry + 0.07f * h
        touchpad.rect.set(midX - tw / 2f, tTop, midX + tw / 2f, tTop + th)
        val ww = 0.15f * h
        val hh = 0.075f * h
        val sy = ry + 0.20f * h
        share.rect.set(touchpad.rect.left - 0.03f * h - ww, sy - hh / 2f, touchpad.rect.left - 0.03f * h, sy + hh / 2f)
        options.rect.set(touchpad.rect.right + 0.03f * h, sy - hh / 2f, touchpad.rect.right + 0.03f * h + ww, sy + hh / 2f)
        home.round(midX, ry + 0.66f * h, 0.06f * h)
        menuCx = midX
        menuCy = ry + 0.45f * h
        menuR = 0.05f * h

        // Side button (bottom-left): plain gamepad <-> Xbox 360 conversion
        val mw = 0.34f * h
        val mh = 0.11f * h
        val mx = rx + 0.03f * rw
        val my = ry + 0.86f * h
        modeRect.set(mx, my, mx + mw, my + mh)

        recordBase()
        applyOffsets()
    }

    // ------------------------------------------------------------------ layout editing

    private fun recordBase() {
        base.clear()
        for ((id, k) in keyIds) {
            base[id] = if (k.kind == Kind.FACE || k.kind == Kind.ROUND) PointF(k.cx, k.cy)
            else PointF(k.rect.centerX(), k.rect.centerY())
        }
        base["face"] = PointF(
            (triangle.cx + circle.cx + cross.cx + square.cx) / 4f,
            (triangle.cy + circle.cy + cross.cy + square.cy) / 4f
        )
        base["lstick"] = PointF(leftStick.cx, leftStick.cy)
        base["rstick"] = PointF(rightStick.cx, rightStick.cy)
        base["dpad"] = PointF(dpadCx, dpadCy)
        base["mode"] = PointF(modeRect.centerX(), modeRect.centerY())
    }

    private fun stickOff(s: Stick): Boolean = (if (s === leftStick) "lstick" else "rstick") in disabled

    /** Hidden controls are not drawn (or touchable) while playing; in edit mode they show faded so they can be brought back. */
    private inline fun drawItem(c: Canvas, id: String, block: () -> Unit) {
        val off = id in disabled
        if (off && !editMode) return
        if (off) {
            val saved = c.saveLayerAlpha(0f, 0f, width.toFloat(), height.toFloat(), 70)
            block()
            c.restoreToCount(saved)
        } else {
            block()
        }
    }

    private fun applyOffsets() {
        for ((id, o) in offsets) {
            val s = o[2]
            val dx = o[0] * rw
            val dy = o[1] * rh
            if (dx == 0f && dy == 0f && s == 1f) continue
            if (id == "face") {
                val p = base["face"] ?: continue
                for (f in listOf(triangle, circle, cross, square)) {
                    f.cx = p.x + (f.cx - p.x) * s + dx
                    f.cy = p.y + (f.cy - p.y) * s + dy
                    f.r *= s
                }
                continue
            }
            val k = if (id in faceIds) null else keyIds[id]
            when {
                k != null -> {
                    if (k.kind == Kind.FACE || k.kind == Kind.ROUND) {
                        k.r *= s
                        k.cx += dx
                        k.cy += dy
                    } else {
                        val cx = k.rect.centerX()
                        val cy = k.rect.centerY()
                        val hw = k.rect.width() * s / 2f
                        val hh = k.rect.height() * s / 2f
                        k.rect.set(cx - hw + dx, cy - hh + dy, cx + hw + dx, cy + hh + dy)
                    }
                }
                id == "lstick" -> {
                    leftStick.baseR *= s
                    leftStick.cx += dx
                    leftStick.cy += dy
                }
                id == "rstick" -> {
                    rightStick.baseR *= s
                    rightStick.cx += dx
                    rightStick.cy += dy
                }
                id == "dpad" -> {
                    if (s != 1f) {
                        val m = Matrix()
                        m.setScale(s, s, dpadCx, dpadCy)
                        dpadPath.transform(m)
                        dpadR *= s
                    }
                    dpadCx += dx
                    dpadCy += dy
                    dpadPath.offset(dx, dy)
                }
                id == "mode" -> {
                    val cx = modeRect.centerX()
                    val cy = modeRect.centerY()
                    val hw = modeRect.width() * s / 2f
                    val hh = modeRect.height() * s / 2f
                    modeRect.set(cx - hw + dx, cy - hh + dy, cx + hw + dx, cy + hh + dy)
                }
            }
        }
    }

    private fun itemBounds(id: String, out: RectF): Boolean {
        if (id == "face") {
            val fs = listOf(triangle, circle, cross, square)
            out.set(fs.minOf { it.cx - it.r }, fs.minOf { it.cy - it.r }, fs.maxOf { it.cx + it.r }, fs.maxOf { it.cy + it.r })
            return true
        }
        val k = if (id in faceIds) null else keyIds[id]
        when {
            k != null -> {
                if (k.kind == Kind.FACE || k.kind == Kind.ROUND) out.set(k.cx - k.r, k.cy - k.r, k.cx + k.r, k.cy + k.r)
                else out.set(k.rect)
            }
            id == "lstick" -> out.set(leftStick.cx - leftStick.baseR, leftStick.cy - leftStick.baseR, leftStick.cx + leftStick.baseR, leftStick.cy + leftStick.baseR)
            id == "rstick" -> out.set(rightStick.cx - rightStick.baseR, rightStick.cy - rightStick.baseR, rightStick.cx + rightStick.baseR, rightStick.cy + rightStick.baseR)
            id == "dpad" -> out.set(dpadCx - dpadR, dpadCy - dpadR, dpadCx + dpadR, dpadCy + dpadR)
            id == "mode" -> out.set(modeRect)
            else -> return false
        }
        return true
    }

    private fun hitItem(x: Float, y: Float): String? {
        val slop = 0.012f * rh
        for ((id, k) in keyIds) if (k.contains(x, y, slop)) return if (id in faceIds) "face" else id
        if (inModeRect(x, y)) return "mode"
        if (hypot(x - leftStick.cx, y - leftStick.cy) <= leftStick.baseR) return "lstick"
        if (hypot(x - rightStick.cx, y - rightStick.cy) <= rightStick.baseR) return "rstick"
        if (hypot(x - dpadCx, y - dpadCy) <= dpadR * 1.1f) return "dpad"
        return null
    }

    private fun moveItem(id: String, dxPx: Float, dyPx: Float) {
        val b = base[id] ?: return
        if (rw <= 0f || rh <= 0f) return
        val o = offsets.getOrPut(id) { floatArrayOf(0f, 0f, 1f) }
        // keep the control's centre inside the usable screen area
        o[0] = (o[0] * rw + dxPx).coerceIn(rx - b.x, rx + rw - b.x) / rw
        o[1] = (o[1] * rh + dyPx).coerceIn(ry - b.y, ry + rh - b.y) / rh
        layoutControls()
        invalidate()
    }

    private fun handleEditTouch(e: MotionEvent): Boolean {
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                val x = e.x
                val y = e.y
                dragMoved = false
                if (hypot(x - menuCx, y - menuCy) <= menuR * 1.3f) {
                    menuPointer = e.getPointerId(0)
                } else {
                    dragId = hitItem(x, y)
                    if (dragId != null) {
                        dragPointer = e.getPointerId(0)
                        lastX = x
                        lastY = y
                        downX = x
                        downY = y
                    }
                }
                invalidate()
            }
            MotionEvent.ACTION_MOVE -> {
                val id = dragId
                if (id != null) {
                    val i = e.findPointerIndex(dragPointer)
                    if (i >= 0) {
                        val x = e.getX(i)
                        val y = e.getY(i)
                        if (!dragMoved) {
                            if (hypot(x - downX, y - downY) > touchSlop) {
                                dragMoved = true
                                lastX = x
                                lastY = y
                            }
                        } else {
                            moveItem(id, x - lastX, y - lastY)
                            lastX = x
                            lastY = y
                        }
                    }
                }
            }
            MotionEvent.ACTION_UP -> {
                if (menuPointer != -1) {
                    menuPointer = -1
                    if (hypot(e.x - menuCx, e.y - menuCy) <= menuR * 1.6f) onMenu?.invoke()
                }
                val id = dragId
                if (id != null && !dragMoved) onItemTap?.invoke(id)
                dragId = null
                dragPointer = -1
                invalidate()
            }
            MotionEvent.ACTION_CANCEL -> {
                dragId = null
                dragPointer = -1
                menuPointer = -1
                invalidate()
            }
        }
        return true
    }

    private fun drawEditOverlay(c: Canvas) {
        val ids = ArrayList<String>(keyIds.keys.filter { it !in faceIds })
        ids.addAll(listOf("face", "lstick", "rstick", "dpad", "mode"))
        for (id in ids) {
            if (!itemBounds(id, tmpRect)) continue
            tmpRect.inset(-6f, -6f)
            dash.color = when {
                id == dragId -> 0xFFFFFFFF.toInt()
                id in disabled -> 0xFF64748B.toInt()
                else -> 0xFFFBBF24.toInt()
            }
            c.drawRoundRect(tmpRect, 14f, 14f, dash)
        }
    }

    /** "id:dx,dy,scale,on;..." - empty string = default layout. */
    fun exportLayout(): String {
        val ids = LinkedHashSet<String>()
        for ((id, o) in offsets) if (o[0] != 0f || o[1] != 0f || o[2] != 1f) ids.add(id)
        ids.addAll(disabled)
        return ids.joinToString(";") { id ->
            val o = offsets[id]
            "$id:${o?.get(0) ?: 0f},${o?.get(1) ?: 0f},${o?.get(2) ?: 1f},${if (id in disabled) 0 else 1}"
        }
    }

    fun importLayout(s: String?) {
        offsets.clear()
        disabled.clear()
        if (!s.isNullOrBlank()) {
            for (part in s.split(";")) {
                try {
                    val (id, v) = part.split(":")
                    if (id in faceIds) continue // old per-button entries: the face buttons are a group now
                    val n = v.split(",")
                    val scale = (n.getOrNull(2)?.toFloat() ?: 1f).coerceIn(0.5f, 2f)
                    offsets[id] = floatArrayOf(n[0].toFloat(), n[1].toFloat(), scale)
                    if (n.getOrNull(3) == "0") disabled.add(id)
                } catch (_: Exception) {
                }
            }
        }
        layoutControls()
        invalidate()
    }

    fun resetLayout() {
        offsets.clear()
        disabled.clear()
        layoutControls()
        invalidate()
    }

    fun itemScale(id: String): Float = offsets[id]?.get(2) ?: 1f

    fun setItemScale(id: String, scale: Float) {
        offsets.getOrPut(id) { floatArrayOf(0f, 0f, 1f) }[2] = scale.coerceIn(0.5f, 2f)
        layoutControls()
        invalidate()
    }

    fun itemEnabled(id: String): Boolean = id !in disabled

    fun setItemEnabled(id: String, on: Boolean) {
        if (on) disabled.remove(id) else disabled.add(id)
        invalidate()
    }

    fun resetItem(id: String) {
        offsets.remove(id)
        disabled.remove(id)
        layoutControls()
        invalidate()
    }

    private fun inModeRect(x: Float, y: Float): Boolean {
        if (!editMode && "mode" in disabled) return false
        val s = 0.02f * rh
        return x >= modeRect.left - s && x <= modeRect.right + s &&
                y >= modeRect.top - s && y <= modeRect.bottom + s
    }

    private fun toggleMode() {
        passthrough = !passthrough
        if (haptics) performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
        onModeChanged?.invoke(passthrough)
        emit()
    }

    // ------------------------------------------------------------------ touch

    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (editMode) return handleEditTouch(e)
        var skip = -1
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                val i = e.actionIndex
                val x = e.getX(i)
                val y = e.getY(i)
                val id = e.getPointerId(i)
                if (hypot(x - menuCx, y - menuCy) <= menuR * 1.3f) {
                    menuPointer = id
                } else if (inModeRect(x, y)) {
                    modePointer = id
                } else {
                    for (s in sticks) {
                        if (s.pointer == -1 && !stickOff(s) && hypot(x - s.cx, y - s.cy) <= s.baseR * 1.4f) {
                            s.pointer = id
                            break
                        }
                    }
                }
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> {
                val i = e.actionIndex
                val id = e.getPointerId(i)
                if (id == menuPointer) {
                    menuPointer = -1
                    if (hypot(e.getX(i) - menuCx, e.getY(i) - menuCy) <= menuR * 1.6f) onMenu?.invoke()
                }
                if (id == modePointer) {
                    modePointer = -1
                    if (inModeRect(e.getX(i), e.getY(i))) toggleMode()
                }
                for (s in sticks) {
                    if (s.pointer == id) {
                        s.pointer = -1
                        s.vx = 0f
                        s.vy = 0f
                    }
                }
                skip = i
            }
            MotionEvent.ACTION_CANCEL -> {
                releaseAll()
                return true
            }
        }

        for (i in 0 until e.pointerCount) {
            if (i == skip) continue
            val id = e.getPointerId(i)
            for (s in sticks) if (s.pointer == id) s.moveTo(e.getX(i), e.getY(i))
        }
        recompute(e, skip)
        return true
    }

    private fun recompute(e: MotionEvent, skipIndex: Int) {
        val slop = 0.012f * rh
        val pressed = BooleanArray(keys.size)
        var newHat = GamepadDescriptor.HAT_NEUTRAL

        for (i in 0 until e.pointerCount) {
            if (i == skipIndex) continue
            val id = e.getPointerId(i)
            if (id == menuPointer || id == modePointer || sticks.any { it.pointer == id }) continue
            val x = e.getX(i)
            val y = e.getY(i)

            val d = hypot(x - dpadCx, y - dpadCy)
            if ("dpad" !in disabled && d <= dpadR * 1.25f && d >= dpadR * 0.16f) {
                newHat = hatFor(x - dpadCx, y - dpadCy)
                continue
            }
            for (k in keys.indices) if (keyGroup[k] !in disabled && keys[k].contains(x, y, slop)) pressed[k] = true
        }

        var buzz = newHat != GamepadDescriptor.HAT_NEUTRAL && hat == GamepadDescriptor.HAT_NEUTRAL
        for (k in keys.indices) {
            if (pressed[k] && !keys[k].down) buzz = true
            keys[k].down = pressed[k]
        }
        hat = newHat
        if (haptics && buzz) performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
        emit()
    }

    /** 0 = up, 1 = up-right, ... 7 = up-left (clockwise, 45 degree sectors). */
    private fun hatFor(dx: Float, dy: Float): Int {
        var a = Math.toDegrees(atan2(dx.toDouble(), (-dy).toDouble()))
        if (a < 0) a += 360.0
        return (((a + 22.5) / 45.0).toInt()) % 8
    }

    /** Forces the current state (including the mode flag) to be sent again. */
    fun resend() {
        lastReport = ByteArray(0)
        emit()
    }

    fun releaseAll() {
        for (s in sticks) {
            s.pointer = -1
            s.vx = 0f
            s.vy = 0f
        }
        for (k in keys) k.down = false
        hat = GamepadDescriptor.HAT_NEUTRAL
        menuPointer = -1
        modePointer = -1
        emit()
    }

    override fun onDetachedFromWindow() {
        super.onDetachedFromWindow()
        releaseAll()
    }

    private fun axis(v: Float): Byte =
        ((v.coerceIn(-1f, 1f) + 1f) * 127.5f).roundToInt().coerceIn(0, 255).toByte()

    private fun emit() {
        var bits = 0
        for (k in keys) if (k.down) bits = bits or k.bit
        val r = ByteArray(GamepadDescriptor.REPORT_SIZE)
        r[0] = bits.toByte()
        r[1] = (bits shr 8).toByte()
        r[2] = (hat or (if (passthrough) GamepadDescriptor.FLAG_PASSTHROUGH else 0)).toByte()
        r[3] = axis(leftStick.vx)
        r[4] = axis(leftStick.vy)
        r[5] = axis(rightStick.vx)
        r[6] = axis(rightStick.vy)
        r[7] = (if (l2.down) 255 else 0).toByte()
        r[8] = (if (r2.down) 255 else 0).toByte()
        invalidate()
        if (!r.contentEquals(lastReport)) {
            lastReport = r
            onReport?.invoke(r)
        }
    }

    // ------------------------------------------------------------------ drawing

    override fun onDraw(c: Canvas) {
        c.drawColor(BG)
        if (rw <= 0f) return
        drawItem(c, "dpad") { drawDpad(c) }
        for ((id, k) in keyIds) drawItem(c, if (id in faceIds) "face" else id) { drawKey(c, k) }
        drawItem(c, "lstick") { drawStick(c, leftStick) }
        drawItem(c, "rstick") { drawStick(c, rightStick) }
        drawMenu(c)
        drawItem(c, "mode") { drawMode(c) }
        if (editMode) drawEditOverlay(c)
    }

    private fun drawOutline(c: Canvas, w: Float) {
        stroke.color = EDGE
        stroke.strokeWidth = w
    }

    private fun drawDpad(c: Canvas) {
        fill.color = KEY_UP
        c.drawPath(dpadPath, fill)
        drawOutline(c, dpadR * 0.03f)
        c.drawPath(dpadPath, stroke)

        val up = hat == 7 || hat == 0 || hat == 1
        val right = hat in 1..3
        val down = hat in 3..5
        val left = hat in 5..7
        val active = booleanArrayOf(up, right, down, left)
        val arm = dpadR * 0.30f
        for (i in 0 until 4) {
            c.save()
            c.rotate(90f * i, dpadCx, dpadCy)
            fill.color = if (active[i]) ACTIVE else LABEL_DIM
            tmpPath.rewind()
            tmpPath.moveTo(dpadCx, dpadCy - dpadR * 0.84f)
            tmpPath.lineTo(dpadCx - arm * 0.55f, dpadCy - dpadR * 0.52f)
            tmpPath.lineTo(dpadCx + arm * 0.55f, dpadCy - dpadR * 0.52f)
            tmpPath.close()
            c.drawPath(tmpPath, fill)
            c.restore()
        }
    }

    private fun drawStick(c: Canvas, s: Stick) {
        fill.color = 0xFF111827.toInt()
        c.drawCircle(s.cx, s.cy, s.baseR, fill)
        drawOutline(c, s.baseR * 0.04f)
        c.drawCircle(s.cx, s.cy, s.baseR, stroke)
        stroke.color = 0xFF2B3647.toInt()
        c.drawCircle(s.cx, s.cy, s.travel, stroke)

        val kx = s.cx + s.vx * s.travel
        val ky = s.cy + s.vy * s.travel
        val kr = s.baseR * 0.55f
        fill.color = if (s.pointer != -1) 0xFF64748B.toInt() else 0xFF475569.toInt()
        c.drawCircle(kx, ky, kr, fill)
        stroke.color = 0xFF94A3B8.toInt()
        stroke.strokeWidth = kr * 0.07f
        c.drawCircle(kx, ky, kr, stroke)
        stroke.color = 0xFF334155.toInt()
        c.drawCircle(kx, ky, kr * 0.55f, stroke)
    }

    private fun drawKey(c: Canvas, k: Key) {
        val base = if (k.down) KEY_DOWN else KEY_UP
        when (k.kind) {
            Kind.FACE -> {
                fill.color = base
                c.drawCircle(k.cx, k.cy, k.r, fill)
                drawOutline(c, k.r * 0.06f)
                c.drawCircle(k.cx, k.cy, k.r, stroke)
                drawSymbol(c, k)
            }
            Kind.ROUND -> {
                fill.color = base
                c.drawCircle(k.cx, k.cy, k.r, fill)
                drawOutline(c, k.r * 0.06f)
                c.drawCircle(k.cx, k.cy, k.r, stroke)
                label(c, k.label, k.cx, k.cy, k.r * if (k.label.length > 2) 0.5f else 0.8f, LABEL)
            }
            Kind.RECT -> {
                val rad = k.rect.height() * 0.3f
                fill.color = base
                c.drawRoundRect(k.rect, rad, rad, fill)
                drawOutline(c, k.rect.height() * 0.04f)
                c.drawRoundRect(k.rect, rad, rad, stroke)
                label(c, k.label, k.rect.centerX(), k.rect.centerY(), k.rect.height() * if (k.label.length > 2) 0.34f else 0.46f, LABEL)
            }
            Kind.PAD -> drawPad(c, k)
        }
    }

    private fun drawSymbol(c: Canvas, k: Key) {
        stroke.strokeWidth = k.r * 0.14f
        val r = k.r
        when (k.symbol) {
            'T' -> {
                stroke.color = 0xFF34D399.toInt()
                tmpPath.rewind()
                tmpPath.moveTo(k.cx, k.cy - 0.48f * r)
                tmpPath.lineTo(k.cx - 0.46f * r, k.cy + 0.34f * r)
                tmpPath.lineTo(k.cx + 0.46f * r, k.cy + 0.34f * r)
                tmpPath.close()
                c.drawPath(tmpPath, stroke)
            }
            'O' -> {
                stroke.color = 0xFFF87171.toInt()
                c.drawCircle(k.cx, k.cy, 0.42f * r, stroke)
            }
            'X' -> {
                stroke.color = 0xFF60A5FA.toInt()
                val d = 0.38f * r
                c.drawLine(k.cx - d, k.cy - d, k.cx + d, k.cy + d, stroke)
                c.drawLine(k.cx - d, k.cy + d, k.cx + d, k.cy - d, stroke)
            }
            'S' -> {
                stroke.color = 0xFFF472B6.toInt()
                val d = 0.38f * r
                tmpRect.set(k.cx - d, k.cy - d, k.cx + d, k.cy + d)
                c.drawRect(tmpRect, stroke)
            }
        }
    }

    private fun drawPad(c: Canvas, k: Key) {
        val rad = k.rect.height() * 0.12f
        fill.color = if (k.down) 0xFF1E293B.toInt() else 0xFF0F172A.toInt()
        c.drawRoundRect(k.rect, rad, rad, fill)
        drawOutline(c, k.rect.height() * 0.015f)
        c.drawRoundRect(k.rect, rad, rad, stroke)

        // player light bar
        val color = barColor ?: PLAYER_COLORS[(player - 1).coerceIn(0, PLAYER_COLORS.size - 1)]
        val bw = k.rect.width() * 0.28f
        tmpRect.set(k.rect.centerX() - bw, k.rect.top - 0.05f * rh, k.rect.centerX() + bw, k.rect.top - 0.02f * rh)
        fill.color = if (connected) color else (color and 0x00FFFFFF) or (90 shl 24)
        c.drawRoundRect(tmpRect, tmpRect.height() / 2f, tmpRect.height() / 2f, fill)

        val maxW = k.rect.width() * 0.9f
        fitLabel(c, "Amr3D stick · P$player", k.rect.centerX(), k.rect.centerY() - k.rect.height() * 0.12f,
            k.rect.height() * 0.2f, maxW, LABEL_DIM)
        fitLabel(c, if (editMode) editHint else statusText, k.rect.centerX(), k.rect.centerY() + k.rect.height() * 0.18f,
            k.rect.height() * 0.15f, maxW, if (editMode) 0xFFFBBF24.toInt() else statusColor)
    }

    private fun drawMenu(c: Canvas) {
        fill.color = KEY_UP
        c.drawCircle(menuCx, menuCy, menuR, fill)
        drawOutline(c, menuR * 0.06f)
        c.drawCircle(menuCx, menuCy, menuR, stroke)
        fill.color = LABEL
        for (i in -1..1) {
            val y = menuCy + i * menuR * 0.32f
            tmpRect.set(menuCx - menuR * 0.45f, y - menuR * 0.06f, menuCx + menuR * 0.45f, y + menuR * 0.06f)
            c.drawRoundRect(tmpRect, menuR * 0.06f, menuR * 0.06f, fill)
        }
        fill.color = statusColor
        c.drawCircle(menuCx + menuR * 0.78f, menuCy - menuR * 0.78f, menuR * 0.22f, fill)
    }

    private fun drawMode(c: Canvas) {
        val rad = modeRect.height() / 2f
        val accent = if (passthrough) 0xFF94A3B8.toInt() else 0xFF22C55E.toInt()
        fill.color = KEY_UP
        c.drawRoundRect(modeRect, rad, rad, fill)
        stroke.color = accent
        stroke.strokeWidth = modeRect.height() * 0.05f
        c.drawRoundRect(modeRect, rad, rad, stroke)
        fill.color = accent
        c.drawCircle(modeRect.left + rad, modeRect.centerY(), rad * 0.3f, fill)
        fitLabel(
            c, if (passthrough) "GAMEPAD" else "XBOX 360",
            modeRect.centerX() + rad * 0.3f, modeRect.centerY(),
            modeRect.height() * 0.42f, modeRect.width() - rad * 1.7f, accent
        )
    }

    private fun label(c: Canvas, s: String, x: Float, y: Float, size: Float, color: Int) {
        text.color = color
        text.textSize = size
        val fm = text.fontMetrics
        c.drawText(s, x, y - (fm.ascent + fm.descent) / 2f, text)
    }

    private fun fitLabel(c: Canvas, s: String, x: Float, y: Float, size: Float, maxW: Float, color: Int) {
        if (s.isEmpty()) return
        text.textSize = size
        val w = text.measureText(s)
        val fitted = if (w > maxW && w > 0f) size * maxW / w else size
        label(c, s, x, y, fitted, color)
    }
}
