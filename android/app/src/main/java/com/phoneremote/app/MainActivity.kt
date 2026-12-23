package com.phoneremote.app

import android.Manifest
import android.annotation.SuppressLint
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Bundle
import android.text.InputFilter
import android.text.InputType
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.RadioButton
import android.widget.RadioGroup
import android.widget.ScrollView
import android.widget.SeekBar
import android.widget.TextView
import android.widget.Toast
import androidx.activity.OnBackPressedCallback
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import com.google.android.material.bottomsheet.BottomSheetDialog
import com.phoneremote.app.model.ConnectionMode
import com.phoneremote.app.model.ConnectionState
import com.phoneremote.app.model.HostProfile
import com.phoneremote.app.model.ProtocolJson
import com.phoneremote.app.model.QrPayload
import com.phoneremote.app.net.ConnectionManager
import com.phoneremote.app.store.ProfileStore
import com.phoneremote.app.ui.RealtimeTextBridge
import com.phoneremote.app.ui.TrackpadView
import kotlinx.coroutines.launch

class MainActivity : AppCompatActivity() {

    private lateinit var store: ProfileStore
    private lateinit var conn: ConnectionManager
    private lateinit var trackpad: TrackpadView
    private lateinit var txtStatus: TextView
    private lateinit var dotStatus: View
    private lateinit var txtTrackpadHint: TextView
    private lateinit var keyboardToolbar: LinearLayout
    private lateinit var editRealtimeInput: EditText
    private lateinit var realtimeBridge: RealtimeTextBridge

    private val activeModifiers = linkedMapOf<String, TextView>()
    private var keyboardVisible = false

    private val qrLauncher = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { res ->
        if (res.resultCode == RESULT_OK) {
            val raw = res.data?.getStringExtra(QrScanActivity.EXTRA_QR_RAW) ?: return@registerForActivityResult
            handleScannedQr(raw)
        }
    }

    private val cameraPermLauncher = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) {
            qrLauncher.launch(Intent(this, QrScanActivity::class.java))
        } else {
            Toast.makeText(this, "Cần quyền Camera để quét mã QR trên laptop.", Toast.LENGTH_SHORT).show()
        }
    }

    private val btPermLauncher = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        conn.startIfHasProfile()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)

        store = ProfileStore(this)
        conn = ConnectionManager(this, store)

        trackpad = findViewById(R.id.trackpadView)
        txtStatus = findViewById(R.id.txtStatus)
        dotStatus = findViewById(R.id.dotStatus)
        txtTrackpadHint = findViewById(R.id.txtTrackpadHint)
        keyboardToolbar = findViewById(R.id.keyboardToolbar)
        editRealtimeInput = findViewById(R.id.editRealtimeInput)

        trackpad.localSensitivity = store.loadLocalSensitivity()
        setupTopBar()
        setupTrackpad()
        setupMouseButtons()
        setupKeyboardToolbar()
        observeConnectionState()
        requestBluetoothPermissionIfNeeded()

        // Bấm Back đưa app xuống nền thay vì hủy Activity và ngắt socket ngay
        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                if (keyboardVisible) {
                    toggleKeyboard()
                } else {
                    moveTaskToBack(true)
                }
            }
        })
    }

    override fun onResume() {
        super.onResume()
        conn.onAppForegrounded()
    }

    override fun onPause() {
        super.onPause()
        releaseAllModifiers()
    }

    override fun onStop() {
        super.onStop()
        conn.onAppBackgrounded()
    }

    override fun onDestroy() {
        super.onDestroy()
        conn.pause()
    }

    private fun setupTopBar() {
        findViewById<View>(R.id.btnConnectionStatus).setOnClickListener { showConnectionDialog() }
        findViewById<View>(R.id.btnQr).setOnClickListener { openQrScanner() }
        findViewById<View>(R.id.btnMedia).setOnClickListener { showMediaSheet() }
        findViewById<View>(R.id.btnKeyboard).setOnClickListener { toggleKeyboard() }
    }

    private fun setupTrackpad() {
        trackpad.listener = object : TrackpadView.Listener {
            override fun onMove(dx: Double, dy: Double) = conn.send(ProtocolJson.move(dx, dy))
            override fun onLeftClick() = conn.send(ProtocolJson.button("left", "click"))
            override fun onRightClick() = conn.send(ProtocolJson.button("right", "click"))
            override fun onLeftDragStart() = conn.send(ProtocolJson.button("left", "down"))
            override fun onLeftDragEnd() = conn.send(ProtocolJson.button("left", "up"))
            override fun onScroll(dx: Double, dy: Double) = conn.send(ProtocolJson.scroll(dx, dy))
            override fun onAltTabStart() = conn.send(ProtocolJson.system("alttab_start"))
            override fun onAltTabNext() = conn.send(ProtocolJson.system("alttab_next"))
            override fun onAltTabPrev() = conn.send(ProtocolJson.system("alttab_prev"))
            override fun onAltTabEnd() = conn.send(ProtocolJson.system("alttab_end"))
            override fun onWinTab() = conn.send(ProtocolJson.system("wintab"))
        }
    }

    @SuppressLint("ClickableViewAccessibility")
    private fun setupMouseButtons() {
        bindHoldMouseButton(findViewById(R.id.btnMouseLeft), "left")
        bindHoldMouseButton(findViewById(R.id.btnMouseMiddle), "middle")
        bindHoldMouseButton(findViewById(R.id.btnMouseRight), "right")
    }

    @SuppressLint("ClickableViewAccessibility")
    private fun bindHoldMouseButton(view: View, buttonName: String) {
        view.setOnTouchListener { v, event ->
            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    v.isPressed = true
                    conn.send(ProtocolJson.button(buttonName, "down"))
                    true
                }
                MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    v.isPressed = false
                    conn.send(ProtocolJson.button(buttonName, "up"))
                    true
                }
                else -> false
            }
        }
    }

    private fun setupKeyboardToolbar() {
        realtimeBridge = RealtimeTextBridge(
            editText = editRealtimeInput,
            onBackspace = { n -> conn.send(ProtocolJson.backspace(n)) },
            onText = { s ->
                if (activeModifiers.isNotEmpty() && s.length == 1) {
                    val ch = s[0].uppercaseChar()
                    if (ch in 'A'..'Z' || ch in '0'..'9') {
                        conn.send(ProtocolJson.key(ch.toString(), "tap"))
                        releaseAllModifiers()
                        return@RealtimeTextBridge
                    }
                }
                conn.send(ProtocolJson.text(s))
            },
            onEnter = {
                conn.send(ProtocolJson.key("ENTER", "tap"))
                releaseAllModifiers()
            }
        )
        realtimeBridge.attach()

        val row = findViewById<LinearLayout>(R.id.rowFunctionKeys)
        val keys = listOf(
            "Win+Tab" to "WINTAB",
            "Ctrl" to "CTRL",
            "Alt" to "ALT",
            "Shift" to "SHIFT",
            "Win" to "WIN",
            "Esc" to "ESC",
            "Tab" to "TAB",
            "←" to "LEFT",
            "↑" to "UP",
            "↓" to "DOWN",
            "→" to "RIGHT",
            "Enter" to "ENTER",
            "Bksp" to "BACKSPACE",
            "Del" to "DELETE",
            "Home" to "HOME",
            "End" to "END",
            "F1" to "F1",
            "F2" to "F2",
            "F3" to "F3",
            "F4" to "F4",
            "F5" to "F5",
            "F6" to "F6",
            "F7" to "F7",
            "F8" to "F8",
            "F9" to "F9",
            "F10" to "F10",
            "F11" to "F11",
            "F12" to "F12"
        )
        val modifiers = setOf("CTRL", "ALT", "SHIFT", "WIN")
        val density = resources.displayMetrics.density

        for ((label, keyCode) in keys) {
            val tv = TextView(this).apply {
                text = label
                textSize = 12.5f
                gravity = Gravity.CENTER
                setTextColor(ContextCompat.getColor(this@MainActivity, R.color.text_primary))
                background = ContextCompat.getDrawable(this@MainActivity, R.drawable.bg_button_dark)
                setPadding((11 * density).toInt(), 0, (11 * density).toInt(), 0)
                layoutParams = LinearLayout.LayoutParams(
                    LinearLayout.LayoutParams.WRAP_CONTENT,
                    (36 * density).toInt()
                ).apply {
                    marginEnd = (6 * density).toInt()
                }
                setOnClickListener {
                    if (keyCode == "WINTAB") {
                        conn.send(ProtocolJson.system("wintab"))
                        releaseAllModifiers()
                    } else if (keyCode in modifiers) {
                        toggleModifier(keyCode, this)
                    } else {
                        conn.send(ProtocolJson.key(keyCode, "tap"))
                        releaseAllModifiers()
                    }
                }
            }
            row.addView(tv)
        }
    }

    private fun toggleModifier(keyCode: String, btn: TextView) {
        if (activeModifiers.containsKey(keyCode)) {
            activeModifiers.remove(keyCode)
            btn.background = ContextCompat.getDrawable(this, R.drawable.bg_button_dark)
            conn.send(ProtocolJson.key(keyCode, "up"))
        } else {
            activeModifiers[keyCode] = btn
            btn.background = ContextCompat.getDrawable(this, R.drawable.bg_key_active)
            conn.send(ProtocolJson.key(keyCode, "down"))
        }
    }

    private fun releaseAllModifiers() {
        if (activeModifiers.isEmpty()) return
        for ((keyCode, btn) in activeModifiers.toMap()) {
            btn.background = ContextCompat.getDrawable(this, R.drawable.bg_button_dark)
            conn.send(ProtocolJson.key(keyCode, "up"))
        }
        activeModifiers.clear()
    }

    private fun toggleKeyboard() {
        val imm = getSystemService(Context.INPUT_METHOD_SERVICE) as InputMethodManager
        keyboardVisible = !keyboardVisible
        if (keyboardVisible) {
            keyboardToolbar.visibility = View.VISIBLE
            realtimeBridge.resetField()
            editRealtimeInput.requestFocus()
            editRealtimeInput.post {
                imm.showSoftInput(editRealtimeInput, InputMethodManager.SHOW_IMPLICIT)
            }
        } else {
            releaseAllModifiers()
            imm.hideSoftInputFromWindow(editRealtimeInput.windowToken, 0)
            keyboardToolbar.visibility = View.GONE
        }
    }

    private fun showMediaSheet() {
        val sheet = BottomSheetDialog(this)
        val view = layoutInflater.inflate(R.layout.bottom_sheet_media, null)
        sheet.setContentView(view)

        view.findViewById<View>(R.id.btnVolDown).setOnClickListener { conn.send(ProtocolJson.system("vol_down")) }
        view.findViewById<View>(R.id.btnVolMute).setOnClickListener { conn.send(ProtocolJson.system("vol_mute")) }
        view.findViewById<View>(R.id.btnVolUp).setOnClickListener { conn.send(ProtocolJson.system("vol_up")) }
        view.findViewById<View>(R.id.btnMediaPrev).setOnClickListener { conn.send(ProtocolJson.system("media_prev")) }
        view.findViewById<View>(R.id.btnMediaPlay).setOnClickListener { conn.send(ProtocolJson.system("media_play")) }
        view.findViewById<View>(R.id.btnMediaNext).setOnClickListener { conn.send(ProtocolJson.system("media_next")) }
        view.findViewById<View>(R.id.btnAltTab).setOnClickListener { conn.send(ProtocolJson.system("alttab_tap")) }
        view.findViewById<View>(R.id.btnWinTab).setOnClickListener {
            conn.send(ProtocolJson.system("wintab"))
            sheet.dismiss()
        }
        view.findViewById<View>(R.id.btnLockPc).setOnClickListener {
            AlertDialog.Builder(this)
                .setTitle("Khóa máy tính?")
                .setMessage("Màn hình laptop sẽ bị khóa ngay lập tức.")
                .setPositiveButton("Khóa ngay") { _, _ ->
                    conn.send(ProtocolJson.system("lock"))
                    sheet.dismiss()
                }
                .setNegativeButton("Hủy", null)
                .show()
        }
        sheet.show()
    }

    private fun showConnectionDialog() {
        val sheet = BottomSheetDialog(this)
        val view = layoutInflater.inflate(R.layout.dialog_connection, null)
        sheet.setContentView(view)

        val profile = conn.getProfile()
        val txtSummary = view.findViewById<TextView>(R.id.txtHostSummary)
        txtSummary.text = if (profile == null) {
            "Chưa ghép nối với máy tính nào. Hãy bấm nút Quét QR ở góc trên."
        } else {
            val lanStr = profile.ips.firstOrNull()?.let { "$it:${profile.port}" } ?: "Chưa có"
            val btStr = profile.btMac ?: "Chưa có"
            val netStr = if (profile.tunnelUrl.isNullOrBlank()) "Chưa bật" else "Đã cấu hình"
            "Máy tính: ${profile.hostName}\nWi-Fi: $lanStr | BT: $btStr | Internet: $netStr"
        }

        val rg = view.findViewById<RadioGroup>(R.id.rgConnectionMode)
        when (conn.getMode()) {
            ConnectionMode.AUTO -> view.findViewById<RadioButton>(R.id.rbModeAuto).isChecked = true
            ConnectionMode.LAN -> view.findViewById<RadioButton>(R.id.rbModeLan).isChecked = true
            ConnectionMode.BLUETOOTH -> view.findViewById<RadioButton>(R.id.rbModeBluetooth).isChecked = true
            ConnectionMode.INTERNET -> view.findViewById<RadioButton>(R.id.rbModeInternet).isChecked = true
        }

        rg.setOnCheckedChangeListener { _, checkedId ->
            val newMode = when (checkedId) {
                R.id.rbModeLan -> ConnectionMode.LAN
                R.id.rbModeBluetooth -> ConnectionMode.BLUETOOTH
                R.id.rbModeInternet -> ConnectionMode.INTERNET
                else -> ConnectionMode.AUTO
            }
            conn.setMode(newMode)
        }

        val txtSens = view.findViewById<TextView>(R.id.txtSensitivityLabel)
        val seek = view.findViewById<SeekBar>(R.id.seekLocalSensitivity)
        val currentSens = store.loadLocalSensitivity()
        seek.progress = ((currentSens - 0.5f) * 10f).toInt().coerceIn(0, 25)
        txtSens.text = String.format("Hệ số tốc độ chuột trên điện thoại: %.1fx", currentSens)

        seek.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
                val valSens = 0.5f + progress * 0.1f
                txtSens.text = String.format("Hệ số tốc độ chuột trên điện thoại: %.1fx", valSens)
                trackpad.localSensitivity = valSens
                store.saveLocalSensitivity(valSens)
            }
            override fun onStartTrackingTouch(seekBar: SeekBar?) = Unit
            override fun onStopTrackingTouch(seekBar: SeekBar?) = Unit
        })

        val txtLogs = view.findViewById<TextView>(R.id.txtConnectionLogs)
        val scrollLogs = view.findViewById<ScrollView>(R.id.scrollLogBox)
        val logJob = lifecycleScope.launch {
            conn.logs.collect { lines ->
                txtLogs.text = if (lines.isEmpty()) "Chưa có nhật ký." else lines.joinToString("\n")
                scrollLogs.post { scrollLogs.fullScroll(View.FOCUS_DOWN) }
            }
        }
        sheet.setOnDismissListener { logJob.cancel() }

        view.findViewById<View>(R.id.btnCopyLog).setOnClickListener {
            val content = conn.logs.value.joinToString("\n")
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            cm.setPrimaryClip(ClipData.newPlainText("PhoneRemoteLog", content))
            Toast.makeText(this, "Đã sao chép nhật ký kết nối.", Toast.LENGTH_SHORT).show()
        }
        view.findViewById<View>(R.id.btnClearLog).setOnClickListener {
            conn.clearLogs()
        }

        view.findViewById<View>(R.id.btnReconnectNow).setOnClickListener {
            conn.reconnectNow()
        }
        view.findViewById<View>(R.id.btnCloseDialog).setOnClickListener { sheet.dismiss() }
        sheet.show()
    }

    private fun openQrScanner() {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) {
            qrLauncher.launch(Intent(this, QrScanActivity::class.java))
        } else {
            cameraPermLauncher.launch(Manifest.permission.CAMERA)
        }
    }

    private fun handleScannedQr(raw: String) {
        val qr = QrPayload.parse(raw)
        if (qr == null) {
            Toast.makeText(this, "Mã QR không hợp lệ.", Toast.LENGTH_SHORT).show()
            return
        }

        val existing = store.loadHostProfile()
        val sameHostWithToken = existing != null && existing.hostId == qr.hostId && !existing.deviceToken.isNullOrBlank()

        if (sameHostWithToken) {
            val updated = HostProfile(
                hostId = qr.hostId,
                hostName = qr.hostName,
                ips = qr.ips,
                port = qr.port,
                btMac = qr.btMac,
                btUuid = qr.btUuid,
                tunnelUrl = qr.tunnelUrl ?: existing!!.tunnelUrl,
                deviceToken = existing!!.deviceToken,
                pendingPairToken = qr.pairToken
            )
            store.saveHostProfile(updated)
            conn.connectWithProfile(updated)
            Toast.makeText(this, "Đã cập nhật thông tin kết nối cho ${qr.hostName}.", Toast.LENGTH_SHORT).show()
            return
        }

        if (qr.pinRequired) {
            promptPinAndPair(qr)
        } else {
            startPairing(qr, null)
        }
    }

    private fun promptPinAndPair(qr: QrPayload) {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_NUMBER
            hint = "Nhập 6 số hiển thị trên laptop"
            filters = arrayOf(InputFilter.LengthFilter(6))
        }

        AlertDialog.Builder(this)
            .setTitle("Nhập mã PIN ghép nối")
            .setMessage("Laptop ${qr.hostName} yêu cầu mã PIN 6 số.")
            .setView(input)
            .setPositiveButton("Kết nối") { _, _ ->
                startPairing(qr, input.text.toString().trim())
            }
            .setNegativeButton("Hủy", null)
            .show()
    }

    private fun startPairing(qr: QrPayload, pin: String?) {
        val profile = HostProfile(
            hostId = qr.hostId,
            hostName = qr.hostName,
            ips = qr.ips,
            port = qr.port,
            btMac = qr.btMac,
            btUuid = qr.btUuid,
            tunnelUrl = qr.tunnelUrl,
            deviceToken = null,
            pendingPairToken = qr.pairToken,
            pendingPin = pin
        )
        conn.connectWithProfile(profile)
    }

    private fun observeConnectionState() {
        lifecycleScope.launch {
            conn.state.collect { st ->
                val dot = dotStatus.background as? GradientDrawable
                when (st) {
                    is ConnectionState.Disconnected -> {
                        dot?.setColor(ContextCompat.getColor(this@MainActivity, R.color.status_disconnected))
                        txtStatus.text = "Chưa kết nối (Bấm Quét QR)"
                        txtTrackpadHint.visibility = View.VISIBLE
                    }
                    is ConnectionState.Connecting -> {
                        dot?.setColor(ContextCompat.getColor(this@MainActivity, R.color.status_connecting))
                        txtStatus.text = st.detail
                    }
                    is ConnectionState.Connected -> {
                        dot?.setColor(ContextCompat.getColor(this@MainActivity, R.color.status_connected))
                        txtStatus.text = "${st.hostName} • ${st.channel.label}"
                        txtTrackpadHint.visibility = View.GONE
                    }
                    is ConnectionState.AuthError -> {
                        dot?.setColor(ContextCompat.getColor(this@MainActivity, R.color.danger_red))
                        txtStatus.text = "Lỗi xác thực"
                        Toast.makeText(this@MainActivity, st.message, Toast.LENGTH_LONG).show()
                    }
                }
            }
        }
    }

    private fun requestBluetoothPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val need = mutableListOf<String>()
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
                need.add(Manifest.permission.BLUETOOTH_CONNECT)
            }
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.BLUETOOTH_SCAN) != PackageManager.PERMISSION_GRANTED) {
                need.add(Manifest.permission.BLUETOOTH_SCAN)
            }
            if (need.isNotEmpty()) {
                btPermLauncher.launch(need.toTypedArray())
            }
        }
    }
}
