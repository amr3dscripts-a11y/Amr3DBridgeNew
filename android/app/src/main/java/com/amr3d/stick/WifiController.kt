package com.amr3d.stick

import android.content.SharedPreferences
import android.os.SystemClock
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.util.Collections
import java.util.Random

/**
 * Sends the gamepad to Amr3DBridge on the PC over Wi-Fi (UDP, port 26760).
 *
 * Packets all start with "A3D" + type:
 *   1 phone -> PC : 4-byte client id + 9-byte report (same layout as the Bluetooth report, without report ID)
 *   2 PC -> phone : R, G, B player colour, repeated twice a second (also the "connected" heartbeat)
 *   3 phone -> LAN broadcast : looking for a bridge
 *   4 PC -> phone : discovery reply + PC name
 */
class WifiController(
    private val prefs: SharedPreferences,
    private val listener: HidController.Listener
) : Link {

    @Volatile private var socket: DatagramSocket? = null
    @Volatile private var running = false
    @Volatile private var target: InetSocketAddress? = null
    @Volatile private var manualIp: String? = null
    @Volatile private var resolvedFor: String? = null
    @Volatile private var hostName: String? = null
    @Volatile private var lastLightRx = 0L
    @Volatile private var latest: ByteArray = GamepadDescriptor.neutralReport()
    @Volatile private var dirty = true
    @Volatile private var lastState: HidController.State? = null
    @Volatile private var lastHost: String? = null

    private val clientId: ByteArray = loadId()

    // ---------------------------------------------------------------- Link

    override fun start() {
        if (running) return
        val s = try {
            DatagramSocket().apply { broadcast = true }
        } catch (_: Exception) {
            listener.onState(HidController.State.UNSUPPORTED, null)
            return
        }
        socket = s
        running = true
        lastLightRx = 0L
        lastState = null
        Thread({ rxLoop(s) }, "wifi-rx").apply { isDaemon = true }.start()
        Thread({ txLoop(s) }, "wifi-tx").apply { isDaemon = true }.start()
        publish()
    }

    override fun stop() {
        running = false
        try {
            socket?.close()
        } catch (_: Exception) {
        }
        socket = null
        target = null
        resolvedFor = null
        hostName = null
        lastLightRx = 0L
    }

    override fun release() = stop()

    override fun submit(report: ByteArray) {
        latest = report
        dirty = true
    }

    /** null (or blank) = find the PC automatically on the local network. */
    fun setHost(ip: String?) {
        manualIp = ip?.trim()?.takeIf { it.isNotEmpty() }
        resolvedFor = null
        if (manualIp == null) target = null
        hostName = null
        lastLightRx = 0L
    }

    // ---------------------------------------------------------------- loops

    private fun txLoop(s: DatagramSocket) {
        var lastSent = 0L
        var lastDiscover = 0L
        while (running) {
            val now = SystemClock.elapsedRealtime()
            val connected = lastLightRx != 0L && now - lastLightRx < CONNECTED_MS

            val m = manualIp
            if (m != null && m != resolvedFor) {
                resolvedFor = m
                target = try {
                    InetSocketAddress(InetAddress.getByName(m), PORT)
                } catch (_: Exception) {
                    null
                }
            }

            if (!connected && m == null && now - lastDiscover >= 1000) {
                lastDiscover = now
                discover(s)
            }

            val t = target
            if (t != null && (dirty || now - lastSent >= 100)) {
                dirty = false
                lastSent = now
                sendReport(s, t)
            }
            publish(now)
            try {
                Thread.sleep(8)
            } catch (_: InterruptedException) {
                return
            }
        }
    }

    private fun rxLoop(s: DatagramSocket) {
        val buf = ByteArray(64)
        val p = DatagramPacket(buf, buf.size)
        while (running) {
            p.length = buf.size
            try {
                s.receive(p)
            } catch (_: Exception) {
                if (!running) break
                continue
            }
            val n = p.length
            if (n < 4 || buf[0] != 0x41.toByte() || buf[1] != 0x33.toByte() || buf[2] != 0x44.toByte()) continue
            when (buf[3].toInt()) {
                2 -> if (n >= 7) {
                    if (target == null) target = InetSocketAddress(p.address, PORT)
                    if (hostName == null) hostName = p.address.hostAddress
                    lastLightRx = SystemClock.elapsedRealtime()
                    listener.onLight(
                        0xFF000000.toInt() or
                                ((buf[4].toInt() and 0xFF) shl 16) or
                                ((buf[5].toInt() and 0xFF) shl 8) or
                                (buf[6].toInt() and 0xFF)
                    )
                    publish()
                }
                4 -> if (manualIp == null) {
                    target = InetSocketAddress(p.address, PORT)
                    if (n > 4) hostName = String(buf, 4, n - 4, Charsets.UTF_8)
                    publish()
                }
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    private fun sendReport(s: DatagramSocket, t: InetSocketAddress) {
        val pkt = ByteArray(17)
        pkt[0] = 0x41; pkt[1] = 0x33; pkt[2] = 0x44; pkt[3] = 1
        System.arraycopy(clientId, 0, pkt, 4, 4)
        System.arraycopy(latest, 0, pkt, 8, GamepadDescriptor.REPORT_SIZE)
        try {
            s.send(DatagramPacket(pkt, pkt.size, t))
        } catch (_: IOException) {
        }
    }

    private fun discover(s: DatagramSocket) {
        val pkt = byteArrayOf(0x41, 0x33, 0x44, 3)
        for (addr in broadcastAddresses()) {
            try {
                s.send(DatagramPacket(pkt, pkt.size, addr, PORT))
            } catch (_: IOException) {
            }
        }
    }

    /** Every interface's broadcast address (covers Wi-Fi and a phone hotspot), plus the global one. */
    private fun broadcastAddresses(): List<InetAddress> {
        val out = ArrayList<InetAddress>()
        try {
            val list = NetworkInterface.getNetworkInterfaces()
            if (list != null) {
                for (ni in Collections.list(list)) {
                    if (!ni.isUp || ni.isLoopback) continue
                    for (ia in ni.interfaceAddresses) ia.broadcast?.let { out.add(it) }
                }
            }
        } catch (_: Exception) {
        }
        try {
            out.add(InetAddress.getByName("255.255.255.255"))
        } catch (_: Exception) {
        }
        return out
    }

    private fun publish(now: Long = SystemClock.elapsedRealtime()) {
        if (!running) return
        val connected = lastLightRx != 0L && now - lastLightRx < CONNECTED_MS
        val st = when {
            connected -> HidController.State.CONNECTED
            target != null -> HidController.State.CONNECTING
            else -> HidController.State.READY
        }
        val host = if (connected) (hostName ?: target?.address?.hostAddress) else null
        if (st != lastState || host != lastHost) {
            lastState = st
            lastHost = host
            listener.onState(st, host)
        }
    }

    private fun loadId(): ByteArray {
        val saved = prefs.getString("wifi_id", null)
        if (saved != null && saved.length == 8) {
            try {
                return ByteArray(4) { saved.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
            } catch (_: NumberFormatException) {
            }
        }
        val b = ByteArray(4).also { Random().nextBytes(it) }
        prefs.edit().putString("wifi_id", b.joinToString("") { "%02x".format(it) }).apply()
        return b
    }

    private companion object {
        const val PORT = 26760
        const val CONNECTED_MS = 2500L
    }
}
