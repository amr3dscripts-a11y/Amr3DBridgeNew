package com.amr3d.stick

import android.annotation.SuppressLint
import android.content.SharedPreferences
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.audiofx.AutomaticGainControl
import android.media.audiofx.NoiseSuppressor
import android.os.SystemClock
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.util.Collections
import java.util.Random
import kotlin.math.abs

/**
 * Wireless microphone: captures the phone mic (48 kHz, mono, 16-bit) and streams it to Amr3DBridge over Wi-Fi (UDP 26760).
 * The phone only does light processing (Android's own noise suppressor / AGC when the phone has them);
 * the heavy noise removal runs in the bridge on the PC.
 *
 * Packets start with "A3D" + type:
 *   5 phone -> PC : 4-byte client id + 2-byte sequence (little endian) + 480 samples (10 ms) of PCM16 little endian
 *   6 PC -> phone : ack + PC name, about twice a second (also the "connected" signal)
 *   3 phone -> LAN broadcast : looking for a bridge       4 PC -> phone : discovery reply + PC name
 */
class MicStreamer(
    private val prefs: SharedPreferences,
    private val cb: Callback
) {
    interface Callback {
        fun onStatus(connected: Boolean, host: String?)
        fun onLevel(level: Float)
    }

    @Volatile var muted = false
    /** Extra gain in dB applied before sending (0..24). Lets you hold the phone further away. */
    @Volatile var gainDb = 0
    @Volatile private var running = false
    @Volatile private var target: InetSocketAddress? = null
    @Volatile private var manualIp: String? = null
    @Volatile private var resolvedFor: String? = null
    @Volatile private var lastAck = 0L
    @Volatile private var hostName: String? = null
    private var socket: DatagramSocket? = null
    private var record: AudioRecord? = null
    private var ns: NoiseSuppressor? = null
    private var agc: AutomaticGainControl? = null
    private val clientId = loadId()
    private var lastConnected: Boolean? = null
    private var lastHost: String? = null

    /** null/blank = find the PC automatically. */
    fun setHost(ip: String?) {
        manualIp = ip?.trim()?.takeIf { it.isNotEmpty() }
        resolvedFor = null
        if (manualIp == null) target = null
        hostName = null
        lastAck = 0L
    }

    /** Needs the RECORD_AUDIO permission. Returns false if the microphone could not be opened. */
    @SuppressLint("MissingPermission")
    fun start(): Boolean {
        if (running) return true
        val min = AudioRecord.getMinBufferSize(RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        if (min <= 0) return false
        val rec = try {
            AudioRecord(
                MediaRecorder.AudioSource.VOICE_COMMUNICATION, RATE,
                AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT,
                maxOf(min, FRAME * 2 * 8)
            )
        } catch (_: Exception) {
            return false
        }
        if (rec.state != AudioRecord.STATE_INITIALIZED) {
            rec.release()
            return false
        }
        val s = try {
            DatagramSocket().apply { broadcast = true }
        } catch (_: Exception) {
            rec.release()
            return false
        }
        try {
            if (NoiseSuppressor.isAvailable()) ns = NoiseSuppressor.create(rec.audioSessionId)?.also { it.enabled = true }
            if (AutomaticGainControl.isAvailable()) agc = AutomaticGainControl.create(rec.audioSessionId)?.also { it.enabled = true }
        } catch (_: Exception) {
        }
        record = rec
        socket = s
        running = true
        lastAck = 0L
        lastConnected = null
        Thread({ rxLoop(s) }, "mic-rx").apply { isDaemon = true }.start()
        Thread({ discoverLoop(s) }, "mic-discover").apply { isDaemon = true }.start()
        Thread({ captureLoop(rec, s) }, "mic-capture").apply { isDaemon = true }.start()
        return true
    }

    fun stop() {
        running = false
        try {
            socket?.close()
        } catch (_: Exception) {
        }
        socket = null
        try {
            record?.stop()
        } catch (_: Exception) {
        }
        try {
            ns?.release()
            agc?.release()
        } catch (_: Exception) {
        }
        ns = null
        agc = null
        try {
            record?.release()
        } catch (_: Exception) {
        }
        record = null
        target = null
        resolvedFor = null
        hostName = null
        lastAck = 0L
    }

    // ---------------------------------------------------------------- loops

    private fun captureLoop(rec: AudioRecord, s: DatagramSocket) {
        try {
            rec.startRecording()
        } catch (_: Exception) {
            running = false
            return
        }
        val shorts = ShortArray(FRAME)
        val pkt = ByteArray(10 + FRAME * 2)
        pkt[0] = 0x41; pkt[1] = 0x33; pkt[2] = 0x44; pkt[3] = 5
        System.arraycopy(clientId, 0, pkt, 4, 4)
        var seq = 0
        var n10 = 0
        while (running) {
            var got = 0
            while (got < FRAME && running) {
                val n = rec.read(shorts, got, FRAME - got)
                if (n <= 0) {
                    running = false
                    break
                }
                got += n
            }
            if (!running) break

            val g = Math.pow(10.0, gainDb / 20.0).toFloat()
            if (gainDb != 0) {
                for (i in 0 until FRAME) {
                    shorts[i] = (shorts[i] * g).toInt().coerceIn(-32768, 32767).toShort()
                }
            }
            var peak = 0
            for (i in 0 until FRAME) {
                val v = abs(shorts[i].toInt())
                if (v > peak) peak = v
            }
            val mute = muted
            pkt[8] = (seq and 0xFF).toByte()
            pkt[9] = ((seq shr 8) and 0xFF).toByte()
            seq = (seq + 1) and 0xFFFF
            for (i in 0 until FRAME) {
                val v = if (mute) 0 else shorts[i].toInt()
                pkt[10 + i * 2] = (v and 0xFF).toByte()
                pkt[11 + i * 2] = ((v shr 8) and 0xFF).toByte()
            }

            val m = manualIp
            if (m != null && m != resolvedFor) {
                resolvedFor = m
                target = try {
                    InetSocketAddress(InetAddress.getByName(m), PORT)
                } catch (_: Exception) {
                    null
                }
            }
            val t = target
            if (t != null) {
                try {
                    s.send(DatagramPacket(pkt, pkt.size, t))
                } catch (_: IOException) {
                }
            }
            if (++n10 >= 5) { // UI updates 20 times a second, not 100
                n10 = 0
                cb.onLevel(if (mute) 0f else (peak / 32768f))
                publish()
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
                4 -> if (manualIp == null) {
                    target = InetSocketAddress(p.address, PORT)
                    if (n > 4) hostName = String(buf, 4, n - 4, Charsets.UTF_8)
                }
                6 -> {
                    if (target == null) target = InetSocketAddress(p.address, PORT)
                    if (n > 4) hostName = String(buf, 4, n - 4, Charsets.UTF_8)
                    lastAck = SystemClock.elapsedRealtime()
                    publish()
                }
            }
        }
    }

    private fun discoverLoop(s: DatagramSocket) {
        val pkt = byteArrayOf(0x41, 0x33, 0x44, 3)
        while (running) {
            val connected = lastAck != 0L && SystemClock.elapsedRealtime() - lastAck < CONNECTED_MS
            if (!connected && manualIp == null) {
                for (addr in broadcastAddresses()) {
                    try {
                        s.send(DatagramPacket(pkt, pkt.size, addr, PORT))
                    } catch (_: IOException) {
                    }
                }
            }
            try {
                Thread.sleep(1000)
            } catch (_: InterruptedException) {
                return
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    private fun publish() {
        if (!running) return
        val connected = lastAck != 0L && SystemClock.elapsedRealtime() - lastAck < CONNECTED_MS
        val host = if (connected) (hostName ?: target?.address?.hostAddress) else null
        if (connected != lastConnected || host != lastHost) {
            lastConnected = connected
            lastHost = host
            cb.onStatus(connected, host)
        }
    }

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

    private fun loadId(): ByteArray {
        val saved = prefs.getString("mic_id", null)
        if (saved != null && saved.length == 8) {
            try {
                return ByteArray(4) { saved.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
            } catch (_: NumberFormatException) {
            }
        }
        val b = ByteArray(4).also { Random().nextBytes(it) }
        prefs.edit().putString("mic_id", b.joinToString("") { "%02x".format(it) }).apply()
        return b
    }

    private companion object {
        const val PORT = 26760
        const val RATE = 48000
        const val FRAME = 480 // 10 ms
        const val CONNECTED_MS = 2500L
    }
}
