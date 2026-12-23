package com.phoneremote.app.net

import android.content.Context
import android.util.Log
import com.phoneremote.app.model.ActiveChannel
import com.phoneremote.app.model.ConnectionMode
import com.phoneremote.app.model.ConnectionState
import com.phoneremote.app.model.HostProfile
import com.phoneremote.app.model.ProtocolJson
import com.phoneremote.app.store.ProfileStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class ConnectionManager(
    private val context: Context,
    private val store: ProfileStore
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _state = MutableStateFlow<ConnectionState>(ConnectionState.Disconnected)
    val state: StateFlow<ConnectionState> = _state

    private val _logs = MutableStateFlow<List<String>>(emptyList())
    val logs: StateFlow<List<String>> = _logs
    private val logLock = Any()
    private val timeFmt = SimpleDateFormat("HH:mm:ss", Locale.US)

    @Volatile
    private var transport: RemoteTransport? = null
    @Volatile
    private var inForeground = true
    @Volatile
    private var pendingPong: CompletableDeferred<Unit>? = null
    private var connectJob: Job? = null
    private var probeJob: Job? = null
    private var currentProfile: HostProfile? = store.loadHostProfile()
    private var mode: ConnectionMode = store.loadConnectionMode()
    private var stopped = false

    fun getProfile(): HostProfile? = currentProfile
    fun getMode(): ConnectionMode = mode

    fun log(msg: String) {
        val line = "[${timeFmt.format(Date())}] $msg"
        Log.i("PhoneRemote", msg)
        synchronized(logLock) {
            val next = (_logs.value + line).takeLast(80)
            _logs.value = next
        }
    }

    fun clearLogs() {
        synchronized(logLock) {
            _logs.value = emptyList()
        }
    }

    fun setMode(newMode: ConnectionMode) {
        mode = newMode
        store.saveConnectionMode(newMode)
        log("Chuyển chế độ kết nối: ${newMode.label}")
        if (currentProfile != null) {
            reconnectNow()
        }
    }

    fun connectWithProfile(profile: HostProfile) {
        currentProfile = profile
        stopped = false
        log("Bắt đầu kết nối tới ${profile.hostName} (LAN=${profile.ips.joinToString(",")}, BT=${profile.btMac ?: "không"}, Tunnel=${if (profile.tunnelUrl.isNullOrBlank()) "không" else "có"})")
        reconnectNow()
    }

    fun onAppForegrounded() {
        inForeground = true
        stopped = false
        if (currentProfile == null) return

        val active = transport
        if (active != null) {
            verifyAliveOrReconnect(active)
            return
        }

        // Tránh hủy phiên đang kết nối (đặc biệt khi onResume chạy ngay sau khi quét QR)
        if (connectJob?.isActive != true) {
            reconnectNow()
        }
    }

    fun onAppBackgrounded() {
        inForeground = false
        cancelProbe()
        // Không đóng socket đang sống để chuyển app ngắn vẫn mượt; chỉ dừng vòng retry nền để đỡ hao pin
        if (transport == null) {
            connectJob?.cancel()
            if (_state.value is ConnectionState.Connecting) {
                _state.value = ConnectionState.Disconnected
            }
        }
    }

    fun startIfHasProfile() = onAppForegrounded()

    fun reconnectNow() {
        val profile = currentProfile ?: run {
            _state.value = ConnectionState.Disconnected
            return
        }
        stopped = false
        connectJob?.cancel()
        closeTransportOnly()
        connectJob = scope.launch {
            runConnectLoop(profile)
        }
    }

    fun pause() {
        stopped = true
        connectJob?.cancel()
        closeTransportOnly()
        _state.value = ConnectionState.Disconnected
    }

    fun send(json: String) {
        val t = transport ?: return
        scope.launch {
            if (!t.send(json)) {
                log("Gửi gói tin thất bại trên kênh ${t.channel.label}, thử kết nối lại.")
                handleUnexpectedDisconnect(t)
            }
        }
    }

    private suspend fun runConnectLoop(initialProfile: HostProfile) {
        var profile = initialProfile
        var retryDelay = 1500L

        while (!stopped) {
            val result = tryConnectOnce(profile)
            when (result) {
                is AttemptResult.Success -> {
                    transport = result.transport
                    val saved = profile.copy(
                        hostName = result.hostName,
                        deviceToken = result.deviceToken,
                        pendingPairToken = null,
                        pendingPin = null
                    )
                    currentProfile = saved
                    store.saveHostProfile(saved)
                    log("Kết nối thành công tới ${result.hostName} qua ${result.transport.channel.label}.")
                    _state.value = ConnectionState.Connected(result.hostName, result.transport.channel)
                    return
                }

                is AttemptResult.AuthRejected -> {
                    // Nếu auth bằng token cũ bị từ chối nhưng vừa có pairToken từ QR mới -> tự thử ghép nối lại
                    if (result.code == "INVALID_TOKEN" && !profile.pendingPairToken.isNullOrBlank() && !profile.deviceToken.isNullOrBlank()) {
                        log("Token cũ không còn hiệu lực, tự chuyển sang ghép nối bằng mã QR mới…")
                        profile = profile.copy(deviceToken = null)
                        continue
                    }
                    log("Xác thực bị từ chối (${result.code}): ${result.message}")
                    _state.value = ConnectionState.AuthError(result.code, result.message)
                    return
                }

                is AttemptResult.Failed -> {
                    log("Tất cả kênh đều chưa kết nối được (${result.reason}). Thử lại sau ${retryDelay / 1000.0}s…")
                    _state.value = ConnectionState.Connecting("Đang thử kết nối lại (${mode.label})…")
                    delay(retryDelay)
                    retryDelay = (retryDelay + 1500L).coerceAtMost(5000L)
                }
            }
        }
    }

    private sealed class AttemptResult {
        data class Success(val transport: RemoteTransport, val deviceToken: String, val hostName: String) : AttemptResult()
        data class AuthRejected(val code: String, val message: String) : AttemptResult()
        data class Failed(val reason: String) : AttemptResult()
    }

    private suspend fun tryConnectOnce(profile: HostProfile): AttemptResult {
        val channelsToTry = when (mode) {
            ConnectionMode.AUTO -> listOf(ActiveChannel.LAN, ActiveChannel.BLUETOOTH, ActiveChannel.INTERNET)
            ConnectionMode.LAN -> listOf(ActiveChannel.LAN)
            ConnectionMode.BLUETOOTH -> listOf(ActiveChannel.BLUETOOTH)
            ConnectionMode.INTERNET -> listOf(ActiveChannel.INTERNET)
        }

        var lastError = "Không có kênh khả dụng"
        for (ch in channelsToTry) {
            if (stopped) return AttemptResult.Failed("stopped")
            when (ch) {
                ActiveChannel.LAN -> {
                    if (profile.ips.isEmpty()) {
                        log("[Wi-Fi] Bỏ qua: hồ sơ không có IP LAN.")
                    }
                    for (ip in profile.ips) {
                        val url = "ws://$ip:${profile.port}/ws"
                        _state.value = ConnectionState.Connecting("Đang thử Wi-Fi ($ip)…")
                        log("[Wi-Fi] Đang kết nối $url …")
                        val r = tryWebSocketChannel(url, ActiveChannel.LAN, 2500L, profile)
                        if (r is AttemptResult.Success || r is AttemptResult.AuthRejected) return r
                        if (r is AttemptResult.Failed) {
                            lastError = r.reason
                            log("[Wi-Fi] Thất bại ($ip): ${r.reason}")
                        }
                    }
                }

                ActiveChannel.BLUETOOTH -> {
                    val mac = profile.btMac
                    if (mac.isNullOrBlank()) {
                        log("[Bluetooth] Bỏ qua: chưa có MAC Bluetooth.")
                    } else {
                        _state.value = ConnectionState.Connecting("Đang thử Bluetooth…")
                        log("[Bluetooth] Đang kết nối RFCOMM tới $mac …")
                        val r = tryBluetoothChannel(mac, profile.btUuid, profile)
                        if (r is AttemptResult.Success || r is AttemptResult.AuthRejected) return r
                        if (r is AttemptResult.Failed) {
                            lastError = r.reason
                            log("[Bluetooth] Thất bại: ${r.reason}")
                        }
                    }
                }

                ActiveChannel.INTERNET -> {
                    val tunnel = profile.tunnelUrl
                    if (tunnel.isNullOrBlank()) {
                        log("[Internet] Bỏ qua: chưa bật Cloudflare Tunnel.")
                    } else {
                        _state.value = ConnectionState.Connecting("Đang thử Internet Tunnel…")
                        log("[Internet] Đang kết nối $tunnel …")
                        val r = tryWebSocketChannel(tunnel, ActiveChannel.INTERNET, 6000L, profile)
                        if (r is AttemptResult.Success || r is AttemptResult.AuthRejected) return r
                        if (r is AttemptResult.Failed) {
                            lastError = r.reason
                            log("[Internet] Thất bại: ${r.reason}")
                        }
                    }
                }

                ActiveChannel.NONE -> Unit
            }
        }
        return AttemptResult.Failed(lastError)
    }

    private suspend fun tryWebSocketChannel(
        url: String,
        channel: ActiveChannel,
        timeoutMs: Long,
        profile: HostProfile
    ): AttemptResult {
        val authResponse = CompletableDeferred<String>()
        var authCompleted = false
        var created: RemoteTransport? = null

        val ws = try {
            WebSocketTransport.connect(
                url = url,
                channel = channel,
                timeoutMs = timeoutMs,
                onMessage = { msg ->
                    if (!authCompleted) {
                        authCompleted = true
                        authResponse.complete(msg)
                    } else if (isPongPayload(msg)) {
                        pendingPong?.complete(Unit)
                    }
                },
                onClosed = { reason ->
                    if (!authResponse.isCompleted) {
                        authResponse.completeExceptionally(IllegalStateException(reason ?: "Đóng kết nối"))
                    } else {
                        log("[${channel.label}] Mất kết nối: ${reason ?: "closed"}")
                        handleUnexpectedDisconnect(created)
                    }
                }
            )
        } catch (e: CancellationException) {
            throw e
        } catch (e: Throwable) {
            return AttemptResult.Failed(e.message ?: e.javaClass.simpleName)
        }

        created = ws
        return completeHandshake(ws, profile, authResponse)
    }

    private suspend fun tryBluetoothChannel(
        mac: String,
        uuid: String,
        profile: HostProfile
    ): AttemptResult {
        val authResponse = CompletableDeferred<String>()
        var authCompleted = false
        var created: RemoteTransport? = null

        val bt = try {
            BluetoothTransport.connect(
                context = context,
                macAddress = mac,
                serviceUuid = uuid,
                timeoutMs = 5000L,
                scope = scope,
                onMessage = { msg ->
                    if (!authCompleted) {
                        authCompleted = true
                        authResponse.complete(msg)
                    } else if (isPongPayload(msg)) {
                        pendingPong?.complete(Unit)
                    }
                },
                onClosed = { reason ->
                    if (!authResponse.isCompleted) {
                        authResponse.completeExceptionally(IllegalStateException(reason ?: "Đóng Bluetooth"))
                    } else {
                        log("[Bluetooth] Mất kết nối: ${reason ?: "closed"}")
                        handleUnexpectedDisconnect(created)
                    }
                }
            )
        } catch (e: CancellationException) {
            throw e
        } catch (e: Throwable) {
            return AttemptResult.Failed("${e.javaClass.simpleName}: ${e.message ?: "Lỗi Bluetooth"}")
        }

        created = bt
        return completeHandshake(bt, profile, authResponse)
    }

    private suspend fun completeHandshake(
        candidate: RemoteTransport,
        profile: HostProfile,
        authResponse: CompletableDeferred<String>
    ): AttemptResult {
        val deviceId = store.getOrCreateDeviceId()
        val deviceName = store.getDeviceName()

        val handshakeJson = if (!profile.deviceToken.isNullOrBlank()) {
            log("[${candidate.channel.label}] Gửi xác thực token đã lưu…")
            ProtocolJson.auth(deviceId, profile.deviceToken)
        } else if (!profile.pendingPairToken.isNullOrBlank()) {
            log("[${candidate.channel.label}] Gửi yêu cầu ghép nối mới (pair)…")
            ProtocolJson.pair(profile.pendingPairToken, profile.pendingPin, deviceId, deviceName)
        } else {
            candidate.close()
            return AttemptResult.AuthRejected("NO_TOKEN", "Vui lòng quét mã QR trên laptop để ghép nối.")
        }

        if (!candidate.send(handshakeJson)) {
            candidate.close()
            return AttemptResult.Failed("Không gửi được gói xác thực")
        }

        val replyRaw = try {
            withTimeout(5000L) { authResponse.await() }
        } catch (e: CancellationException) {
            candidate.close()
            throw e
        } catch (e: Throwable) {
            candidate.close()
            return AttemptResult.Failed("Hết thời gian chờ phản hồi xác thực: ${e.message ?: e.javaClass.simpleName}")
        }

        val reply = runCatching { JSONObject(replyRaw) }.getOrNull()
        if (reply == null) {
            candidate.close()
            return AttemptResult.Failed("Phản hồi xác thực không phải JSON: $replyRaw")
        }

        return when (reply.optString("t")) {
            "auth_ok" -> {
                val token = reply.optString("deviceToken").ifBlank { profile.deviceToken.orEmpty() }
                val hostName = reply.optString("hostName", profile.hostName)
                AttemptResult.Success(candidate, token, hostName)
            }

            "auth_fail" -> {
                candidate.close()
                AttemptResult.AuthRejected(
                    code = reply.optString("code", "AUTH_FAIL"),
                    message = reply.optString("message", "Xác thực thất bại")
                )
            }

            else -> {
                candidate.close()
                AttemptResult.Failed("Phản hồi lạ: $replyRaw")
            }
        }
    }

    private fun verifyAliveOrReconnect(active: RemoteTransport) {
        cancelProbe()
        val pong = CompletableDeferred<Unit>()
        pendingPong = pong
        val timeoutMs = if (active.channel == ActiveChannel.INTERNET) 2500L else 1200L

        probeJob = scope.launch {
            val alive = probeTransportAlive(active, pong, timeoutMs)
            if (pendingPong === pong) pendingPong = null
            if (!alive && transport === active && inForeground && !stopped) {
                log("[${active.channel.label}] Kết nối không phản hồi sau khi quay lại app, đang nối lại ngay…")
                reconnectNow()
            }
        }
    }

    private fun cancelProbe() {
        probeJob?.cancel()
        probeJob = null
        pendingPong?.cancel()
        pendingPong = null
    }

    private fun handleUnexpectedDisconnect(closed: RemoteTransport?) {
        if (stopped) return
        val active = transport ?: return
        if (closed != null && active !== closed) return
        closeTransportOnly()
        if (inForeground) {
            reconnectNow()
        } else {
            _state.value = ConnectionState.Disconnected
        }
    }

    private fun closeTransportOnly() {
        cancelProbe()
        val old = transport
        transport = null
        old?.close()
    }
}

private val PONG_REGEX = Regex(""""t"\s*:\s*"pong"""")

internal fun isPongPayload(msg: String): Boolean = PONG_REGEX.containsMatchIn(msg)

internal suspend fun probeTransportAlive(
    transport: RemoteTransport,
    pongSignal: CompletableDeferred<Unit>,
    timeoutMs: Long
): Boolean {
    if (!transport.send(ProtocolJson.ping())) return false
    return withTimeoutOrNull(timeoutMs) { pongSignal.await() } != null
}
