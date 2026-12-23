package com.phoneremote.app.net

import android.annotation.SuppressLint
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothSocket
import android.content.Context
import com.phoneremote.app.model.ActiveChannel
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.util.UUID

class BluetoothTransport private constructor(
    private val socket: BluetoothSocket,
    private val writer: BufferedWriter
) : RemoteTransport {

    override val channel: ActiveChannel = ActiveChannel.BLUETOOTH
    private val writeLock = Any()

    override fun send(json: String): Boolean {
        return try {
            synchronized(writeLock) {
                writer.write(json)
                writer.newLine()
                writer.flush()
            }
            true
        } catch (_: Throwable) {
            false
        }
    }

    override fun close() {
        runCatching { socket.close() }
    }

    companion object {
        @SuppressLint("MissingPermission")
        suspend fun connect(
            context: Context,
            macAddress: String,
            serviceUuid: String,
            timeoutMs: Long,
            scope: CoroutineScope,
            onMessage: (String) -> Unit,
            onClosed: (String?) -> Unit
        ): BluetoothTransport = withContext(Dispatchers.IO) {
            val mgr = context.getSystemService(Context.BLUETOOTH_SERVICE) as? BluetoothManager
            val adapter = mgr?.adapter
                ?: throw IllegalStateException("Thiết bị không hỗ trợ Bluetooth")
            if (!adapter.isEnabled) {
                throw IllegalStateException("Bluetooth đang tắt")
            }

            val device = adapter.getRemoteDevice(macAddress.uppercase())
            val uuid = UUID.fromString(serviceUuid)
            val socket = device.createRfcommSocketToServiceRecord(uuid)

            try {
                withTimeout(timeoutMs) {
                    runCatching { adapter.cancelDiscovery() }
                    socket.connect()
                }
            } catch (e: Throwable) {
                runCatching { socket.close() }
                throw e
            }

            val reader = BufferedReader(InputStreamReader(socket.inputStream, Charsets.UTF_8))
            val writer = BufferedWriter(OutputStreamWriter(socket.outputStream, Charsets.UTF_8))
            val transport = BluetoothTransport(socket, writer)

            scope.launch(Dispatchers.IO) {
                try {
                    while (socket.isConnected) {
                        val line = reader.readLine() ?: break
                        onMessage(line)
                    }
                    onClosed(null)
                } catch (e: Throwable) {
                    onClosed(e.message)
                } finally {
                    runCatching { socket.close() }
                }
            }

            transport
        }
    }
}
