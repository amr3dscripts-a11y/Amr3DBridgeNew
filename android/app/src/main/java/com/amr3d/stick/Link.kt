package com.amr3d.stick

/** A way of delivering the gamepad to the PC: Bluetooth HID or Wi-Fi (UDP). */
interface Link {
    fun start()
    fun stop()
    fun submit(report: ByteArray)
    fun release()
}
