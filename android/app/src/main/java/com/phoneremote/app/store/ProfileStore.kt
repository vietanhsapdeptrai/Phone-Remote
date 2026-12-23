package com.phoneremote.app.store

import android.content.Context
import android.os.Build
import com.phoneremote.app.model.ConnectionMode
import com.phoneremote.app.model.DEFAULT_BT_UUID
import com.phoneremote.app.model.HostProfile
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

class ProfileStore(context: Context) {
    private val prefs = context.getSharedPreferences("phone_remote_prefs", Context.MODE_PRIVATE)

    fun getOrCreateDeviceId(): String {
        val existing = prefs.getString("device_id", null)
        if (!existing.isNullOrBlank()) return existing
        val created = UUID.randomUUID().toString()
        prefs.edit().putString("device_id", created).apply()
        return created
    }

    fun getDeviceName(): String {
        val brand = Build.MANUFACTURER?.trim().orEmpty()
        val model = Build.MODEL?.trim().orEmpty()
        return when {
            model.startsWith(brand, ignoreCase = true) && model.isNotBlank() -> model
            brand.isNotBlank() && model.isNotBlank() -> "$brand $model"
            else -> "Điện thoại Android"
        }
    }

    fun saveHostProfile(profile: HostProfile) {
        val obj = JSONObject().apply {
            put("hostId", profile.hostId)
            put("hostName", profile.hostName)
            put("ips", JSONArray(profile.ips))
            put("port", profile.port)
            put("btMac", profile.btMac ?: "")
            put("btUuid", profile.btUuid)
            put("tunnelUrl", profile.tunnelUrl ?: "")
            put("deviceToken", profile.deviceToken ?: "")
        }
        prefs.edit().putString("host_profile", obj.toString()).apply()
    }

    fun loadHostProfile(): HostProfile? {
        val raw = prefs.getString("host_profile", null) ?: return null
        return runCatching {
            val obj = JSONObject(raw)
            val ipsArr = obj.optJSONArray("ips") ?: JSONArray()
            val ips = buildList {
                for (i in 0 until ipsArr.length()) {
                    val ip = ipsArr.optString(i)
                    if (ip.isNotBlank()) add(ip)
                }
            }
            HostProfile(
                hostId = obj.getString("hostId"),
                hostName = obj.optString("hostName", "Laptop"),
                ips = ips,
                port = obj.optInt("port", 19780),
                btMac = obj.optString("btMac").takeIf { it.isNotBlank() },
                btUuid = obj.optString("btUuid", DEFAULT_BT_UUID).ifBlank { DEFAULT_BT_UUID },
                tunnelUrl = obj.optString("tunnelUrl").takeIf { it.isNotBlank() },
                deviceToken = obj.optString("deviceToken").takeIf { it.isNotBlank() }
            )
        }.getOrNull()
    }

    fun saveConnectionMode(mode: ConnectionMode) {
        prefs.edit().putString("connection_mode", mode.name).apply()
    }

    fun loadConnectionMode(): ConnectionMode {
        val raw = prefs.getString("connection_mode", ConnectionMode.AUTO.name)
        return runCatching { ConnectionMode.valueOf(raw ?: ConnectionMode.AUTO.name) }
            .getOrDefault(ConnectionMode.AUTO)
    }

    fun saveLocalSensitivity(value: Float) {
        prefs.edit().putFloat("local_sensitivity", value.coerceIn(0.4f, 3.0f)).apply()
    }

    fun loadLocalSensitivity(): Float =
        prefs.getFloat("local_sensitivity", 1.0f).coerceIn(0.4f, 3.0f)
}
