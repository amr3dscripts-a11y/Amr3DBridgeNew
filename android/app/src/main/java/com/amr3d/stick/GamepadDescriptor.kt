package com.amr3d.stick

/**
 * Bluetooth HID report descriptor for a generic 14-button gamepad.
 *
 * Input report (ID 1), 9 data bytes:
 *   [0..1] 16 button bits (14 used)
 *   [2]    hat switch in the low nibble (0 = up ... 7 = up-left, 8 = released)
 *   [3] X  (left stick X)
 *   [4] Y  (left stick Y)
 *   [5] Z  (right stick X)
 *   [6] Rz (right stick Y)
 *   [7] Rx (L2 analog)
 *   [8] Ry (R2 analog)
 *
 * Button order matches the order Windows shows for a DualShock-style pad.
 */
object GamepadDescriptor {
    const val REPORT_ID = 1
    const val REPORT_SIZE = 9
    const val HAT_NEUTRAL = 8

    /** Output report carrying the LED colour (R, G, B) sent by the PC bridge. */
    const val LIGHT_REPORT_ID = 2

    /** Bit 4 of byte [2] (the padding nibble above the hat). 1 = plain gamepad, 0 = Xbox 360 conversion on the bridge. */
    const val FLAG_PASSTHROUGH = 0x10

    const val BTN_SQUARE = 1 shl 0
    const val BTN_CROSS = 1 shl 1
    const val BTN_CIRCLE = 1 shl 2
    const val BTN_TRIANGLE = 1 shl 3
    const val BTN_L1 = 1 shl 4
    const val BTN_R1 = 1 shl 5
    const val BTN_L2 = 1 shl 6
    const val BTN_R2 = 1 shl 7
    const val BTN_SHARE = 1 shl 8
    const val BTN_OPTIONS = 1 shl 9
    const val BTN_L3 = 1 shl 10
    const val BTN_R3 = 1 shl 11
    const val BTN_HOME = 1 shl 12
    const val BTN_TOUCHPAD = 1 shl 13

    private fun b(vararg v: Int) = ByteArray(v.size) { v[it].toByte() }

    val DESCRIPTOR: ByteArray = b(
        0x05, 0x01,             // Usage Page (Generic Desktop)
        0x09, 0x05,             // Usage (Game Pad)
        0xA1, 0x01,             // Collection (Application)
        0x85, REPORT_ID,        //   Report ID

        // 16 buttons
        0x05, 0x09,             //   Usage Page (Button)
        0x19, 0x01,             //   Usage Minimum (1)
        0x29, 0x10,             //   Usage Maximum (16)
        0x15, 0x00,             //   Logical Minimum (0)
        0x25, 0x01,             //   Logical Maximum (1)
        0x75, 0x01,             //   Report Size (1)
        0x95, 0x10,             //   Report Count (16)
        0x81, 0x02,             //   Input (Data, Var, Abs)

        // Hat switch (4 bits) + 4 bits padding
        0x05, 0x01,             //   Usage Page (Generic Desktop)
        0x09, 0x39,             //   Usage (Hat switch)
        0x15, 0x00,             //   Logical Minimum (0)
        0x25, 0x07,             //   Logical Maximum (7)
        0x35, 0x00,             //   Physical Minimum (0)
        0x46, 0x3B, 0x01,       //   Physical Maximum (315)
        0x65, 0x14,             //   Unit (Degrees)
        0x75, 0x04,             //   Report Size (4)
        0x95, 0x01,             //   Report Count (1)
        0x81, 0x42,             //   Input (Data, Var, Abs, Null state)
        0x65, 0x00,             //   Unit (None)
        0x75, 0x04,             //   Report Size (4)
        0x95, 0x01,             //   Report Count (1)
        0x81, 0x03,             //   Input (Const, Var, Abs)

        // Six 8-bit axes: X, Y, Z, Rz, Rx, Ry
        0x05, 0x01,             //   Usage Page (Generic Desktop)
        0x09, 0x30,             //   Usage (X)
        0x09, 0x31,             //   Usage (Y)
        0x09, 0x32,             //   Usage (Z)
        0x09, 0x35,             //   Usage (Rz)
        0x09, 0x33,             //   Usage (Rx)
        0x09, 0x34,             //   Usage (Ry)
        0x15, 0x00,             //   Logical Minimum (0)
        0x26, 0xFF, 0x00,       //   Logical Maximum (255)
        0x35, 0x00,             //   Physical Minimum (0)
        0x46, 0xFF, 0x00,       //   Physical Maximum (255)
        0x75, 0x08,             //   Report Size (8)
        0x95, 0x06,             //   Report Count (6)
        0x81, 0x02,             //   Input (Data, Var, Abs)

        // Output report (ID 2): LED colour from the PC bridge, 3 bytes R, G, B
        0x06, 0x00, 0xFF,       //   Usage Page (Vendor Defined 0xFF00)
        0x09, 0x01,             //   Usage (1)
        0x85, LIGHT_REPORT_ID,  //   Report ID
        0x15, 0x00,             //   Logical Minimum (0)
        0x26, 0xFF, 0x00,       //   Logical Maximum (255)
        0x75, 0x08,             //   Report Size (8)
        0x95, 0x03,             //   Report Count (3)
        0x91, 0x02,             //   Output (Data, Var, Abs)

        0xC0                    // End Collection
    )

    /** Everything released, sticks centred. */
    fun neutralReport(): ByteArray {
        val r = ByteArray(REPORT_SIZE)
        r[2] = HAT_NEUTRAL.toByte()
        for (i in 3..6) r[i] = 128.toByte()
        return r
    }
}
