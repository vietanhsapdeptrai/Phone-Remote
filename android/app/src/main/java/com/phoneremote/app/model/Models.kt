package com.phoneremote.app.model

import org.json.JSONArray
import org.json.JSONObject

const val DEFAULT_BT_UUID = "d4f5a2c0-7b1e-4c90-9f3a-1e8b6c4d2a01"

enum class ConnectionMode(val label: String) {
    AUTO("Tự động"),
    LAN("Wi-Fi / LAN"),
    BLUETOOTH("Bluetooth"),
    INTERNET("Internet")
}

enum class ActiveChannel(val label: String) {
    NONE(""),
    LAN("Wi-Fi"),
    BLUETOOTH("Bluetooth"),
    INTERNET("Internet")
}

sealed class ConnectionState {
    data object Disconnected : ConnectionState()
    data class Connecting(val detail: String) : ConnectionState()
    data class Connected(val hostName: String, val channel: ActiveChannel) : ConnectionState()
    data class AuthError(val code: String, val message: String) : ConnectionState()
}

data class QrPayload(
    val hostId: String,
    val hostName: String,
    val ips: List<String>,
    val port: Int,
    val btMac: String?,
    val btUuid: String,
    val tunnelUrl: String?,
    val pairToken: String,
    val pinRequired: Boolean
) {
    companion object {
        fun parse(raw: String): QrPayload? = runCatching {
            val obj = JSONObject(raw)
            val hostId = obj.optString("hostId")
            val pairToken = obj.optString("pairToken")
            if (hostId.isBlank() || pairToken.isBlank()) return null

            val ipsArr = obj.optJSONArray("ips") ?: JSONArray()
            val ips = buildList {
                for (i in 0 until ipsArr.length()) {
                    val ip = ipsArr.optString(i)
                    if (ip.isNotBlank()) add(ip)
                }
            }

            QrPayload(
                hostId = hostId,
                hostName = obj.optString("hostName", "Laptop"),
                ips = ips,
                port = obj.optInt("port", 19780),
                btMac = obj.optString("btMac").takeIf { it.isNotBlank() && it != "null" },
                btUuid = obj.optString("btUuid", DEFAULT_BT_UUID).ifBlank { DEFAULT_BT_UUID },
                tunnelUrl = obj.optString("tunnel").takeIf { it.isNotBlank() && it != "null" },
                pairToken = pairToken,
                pinRequired = obj.optBoolean("pinRequired", false)
            )
        }.getOrNull()
    }
}

data class HostProfile(
    val hostId: String,
    val hostName: String,
    val ips: List<String>,
    val port: Int,
    val btMac: String?,
    val btUuid: String,
    val tunnelUrl: String?,
    val deviceToken: String? = null,
    val pendingPairToken: String? = null,
    val pendingPin: String? = null
)

object ProtocolJson {
    fun pair(pairToken: String, pin: String?, deviceId: String, deviceName: String): String =
        JSONObject().apply {
            put("t", "pair")
            put("pairToken", pairToken)
            if (!pin.isNullOrBlank()) put("pin", pin)
            put("deviceId", deviceId)
            put("deviceName", deviceName)
        }.toString()

    fun auth(deviceId: String, deviceToken: String): String =
        JSONObject().apply {
            put("t", "auth")
            put("deviceId", deviceId)
            put("deviceToken", deviceToken)
        }.toString()

    fun move(dx: Double, dy: Double): String =
        JSONObject().apply {
            put("t", "mv")
            put("dx", dx)
            put("dy", dy)
        }.toString()

    fun button(btn: String, action: String): String =
        JSONObject().apply {
            put("t", "btn")
            put("b", btn)
            put("a", action)
        }.toString()

    fun scroll(dx: Double, dy: Double): String =
        JSONObject().apply {
            put("t", "scr")
            put("dx", dx)
            put("dy", dy)
        }.toString()

    fun text(s: String): String =
        JSONObject().apply {
            put("t", "txt")
            put("s", s)
        }.toString()

    fun backspace(n: Int): String =
        JSONObject().apply {
            put("t", "bs")
            put("n", n)
        }.toString()

    fun key(k: String, action: String = "tap"): String =
        JSONObject().apply {
            put("t", "key")
            put("k", k)
            put("a", action)
        }.toString()

    fun system(cmd: String): String =
        JSONObject().apply {
            put("t", "sys")
            put("cmd", cmd)
        }.toString()

    fun ping(): String = """{"t":"ping"}"""
}
