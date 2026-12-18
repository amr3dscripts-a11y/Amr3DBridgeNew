package com.amr3d.stick

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothHidDevice
import android.bluetooth.BluetoothHidDeviceAppSdpSettings
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.content.Context
import android.os.SystemClock
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit

/**
 * Registers this phone as a Bluetooth HID gamepad and streams input reports to the host (PC).
 * Every phone is its own Bluetooth device, so several phones running the app show up as
 * several independent gamepads.
 */
@SuppressLint("MissingPermission")
class HidController(context: Context, private val listener: Listener) : Link {

    enum class State { UNSUPPORTED, BT_OFF, STARTING, READY, CONNECTING, CONNECTED }

    interface Listener {
        /** May be called from a background thread. */
        fun onState(state: State, hostName: String?)

        /** The PC bridge sent this player's LED colour (0xAARRGGBB). May be called from a background thread. */
        fun onLight(rgb: Int)
    }

    private val appContext = context.applicationContext
    private val adapter: BluetoothAdapter? =
        (appContext.getSystemService(Context.BLUETOOTH_SERVICE) as? BluetoothManager)?.adapter

    private val callbackExecutor = Executors.newSingleThreadExecutor()
    private var pump: ScheduledExecutorService? = null

    private var hid: BluetoothHidDevice? = null
    @Volatile private var connectedHost: BluetoothDevice? = null
    private var registered = false
    private var connecting = false
    private var unsupported = false
    private var reregister = false

    @Volatile private var latest: ByteArray = GamepadDescriptor.neutralReport()
    @Volatile private var dirty = true
    private var lastSent = 0L

    var playerNumber = 1

    // ---------------------------------------------------------------- public API

    override fun start() {
        val ad = adapter
        if (ad == null) {
            unsupported = true
            publish()
            return
        }
        if (!ad.isEnabled) {
            publish()
            return
        }
        val h = hid
        if (h != null) {
            if (!registered) register()
            publish()
            return
        }
        unsupported = false
        if (!ad.getProfileProxy(appContext, serviceListener, BluetoothProfile.HID_DEVICE)) {
            unsupported = true
        }
        publish()
    }

    override fun stop() {
        pump?.shutdownNow()
        pump = null
        val h = hid
        if (h != null) {
            try {
                if (registered) h.unregisterApp()
            } catch (_: Throwable) {
            }
            try {
                adapter?.closeProfileProxy(BluetoothProfile.HID_DEVICE, h)
            } catch (_: Throwable) {
            }
        }
        hid = null
        registered = false
        connectedHost = null
        connecting = false
        reregister = false
    }

    /** Final cleanup when the activity is destroyed. */
    override fun release() {
        stop()
        callbackExecutor.shutdown()
    }

    /** Latest gamepad state; sent to the host by the background pump. */
    override fun submit(report: ByteArray) {
        latest = report
        dirty = true
    }

    fun pairedDevices(): List<BluetoothDevice> = adapter?.bondedDevices?.toList() ?: emptyList()

    fun connect(device: BluetoothDevice) {
        val h = hid ?: return
        val current = connectedHost
        if (current != null && current.address != device.address) h.disconnect(current)
        connecting = true
        publish()
        if (!h.connect(device)) {
            connecting = false
            publish()
        }
    }

    fun connectByAddress(address: String) {
        pairedDevices().firstOrNull { it.address == address }?.let { connect(it) }
    }

    fun disconnect() {
        val h = hid ?: return
        connectedHost?.let { h.disconnect(it) }
    }

    fun hostAddress(): String? = connectedHost?.address

    /** Changes the player number, which is part of the name the PC sees. Re-registers the gamepad. */
    fun setPlayer(n: Int) {
        playerNumber = n
        val h = hid ?: return
        if (registered) {
            reregister = true
            if (!h.unregisterApp()) reregister = false
        }
    }

    // ---------------------------------------------------------------- internals

    private val serviceListener = object : BluetoothProfile.ServiceListener {
        override fun onServiceConnected(profile: Int, proxy: BluetoothProfile) {
            if (profile != BluetoothProfile.HID_DEVICE) return
            hid = proxy as BluetoothHidDevice
            register()
            startPump()
            publish()
        }

        override fun onServiceDisconnected(profile: Int) {
            if (profile != BluetoothProfile.HID_DEVICE) return
            hid = null
            registered = false
            connectedHost = null
            connecting = false
            publish()
        }
    }

    private val callback = object : BluetoothHidDevice.Callback() {
        override fun onAppStatusChanged(pluggedDevice: BluetoothDevice?, registered: Boolean) {
            this@HidController.registered = registered
            if (registered) {
                if (pluggedDevice != null) connectedHost = pluggedDevice
            } else {
                connectedHost = null
                connecting = false
                if (reregister) {
                    reregister = false
                    register()
                }
            }
            publish()
        }

        override fun onConnectionStateChanged(device: BluetoothDevice, state: Int) {
            when (state) {
                BluetoothProfile.STATE_CONNECTED -> {
                    connectedHost = device
                    connecting = false
                    dirty = true
                }
                BluetoothProfile.STATE_CONNECTING -> connecting = true
                BluetoothProfile.STATE_DISCONNECTING, BluetoothProfile.STATE_DISCONNECTED -> {
                    if (connectedHost?.address == device.address) connectedHost = null
                    connecting = false
                }
            }
            publish()
        }

        override fun onGetReport(device: BluetoothDevice, type: Byte, id: Byte, bufferSize: Int) {
            val h = hid ?: return
            if (type == BluetoothHidDevice.REPORT_TYPE_INPUT && id.toInt() == GamepadDescriptor.REPORT_ID) {
                h.replyReport(device, type, id, latest)
            } else {
                h.reportError(device, BluetoothHidDevice.ERROR_RSP_UNSUPPORTED_REQ)
            }
        }

        override fun onSetReport(device: BluetoothDevice, type: Byte, id: Byte, data: ByteArray) {
            if (type == BluetoothHidDevice.REPORT_TYPE_OUTPUT) handleOutput(id.toInt() and 0xFF, data)
            hid?.reportError(device, BluetoothHidDevice.ERROR_RSP_SUCCESS)
        }

        // Windows WriteFile() on the gamepad arrives on the interrupt channel.
        override fun onInterruptData(device: BluetoothDevice, reportId: Byte, data: ByteArray) {
            handleOutput(reportId.toInt() and 0xFF, data)
        }
    }

    private fun handleOutput(id: Int, data: ByteArray) {
        if (id != GamepadDescriptor.LIGHT_REPORT_ID) return
        // Some stacks include the report ID as the first byte.
        val d = if (data.size >= 4 && (data[0].toInt() and 0xFF) == id) data.copyOfRange(1, data.size) else data
        if (d.size < 3) return
        val rgb = 0xFF000000.toInt() or
                ((d[0].toInt() and 0xFF) shl 16) or
                ((d[1].toInt() and 0xFF) shl 8) or
                (d[2].toInt() and 0xFF)
        listener.onLight(rgb)
    }

    private fun register() {
        val h = hid ?: return
        val sdp = BluetoothHidDeviceAppSdpSettings(
            "Amr3D stick P$playerNumber",
            "Amr3D stick virtual gamepad",
            "Amr3D",
            BluetoothHidDevice.SUBCLASS1_COMBO,
            GamepadDescriptor.DESCRIPTOR
        )
        if (!h.registerApp(sdp, null, null, callbackExecutor, callback)) {
            unsupported = true
            publish()
        }
    }

    private fun startPump() {
        if (pump != null) return
        pump = Executors.newSingleThreadScheduledExecutor().also { ex ->
            ex.scheduleWithFixedDelay({
                try {
                    tick()
                } catch (_: Throwable) {
                }
            }, 0, 8, TimeUnit.MILLISECONDS)
        }
    }

    /** Sends on change (max ~125 Hz) plus a 100 ms keep-alive so a dropped packet can never leave a button stuck. */
    private fun tick() {
        val h = hid ?: return
        val host = connectedHost ?: return
        val now = SystemClock.elapsedRealtime()
        if (dirty || now - lastSent >= KEEPALIVE_MS) {
            dirty = false
            lastSent = now
            h.sendReport(host, GamepadDescriptor.REPORT_ID, latest)
        }
    }

    private fun currentState(): State {
        val ad = adapter
        return when {
            unsupported || ad == null -> State.UNSUPPORTED
            !ad.isEnabled -> State.BT_OFF
            connectedHost != null -> State.CONNECTED
            connecting -> State.CONNECTING
            registered -> State.READY
            else -> State.STARTING
        }
    }

    private fun publish() {
        val host = connectedHost
        listener.onState(currentState(), host?.let { it.name ?: it.address })
    }

    private companion object {
        const val KEEPALIVE_MS = 100L
    }
}
