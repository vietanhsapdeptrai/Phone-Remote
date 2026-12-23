package com.phoneremote.app.ui

import android.text.Editable
import android.text.TextWatcher
import android.view.KeyEvent
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.widget.EditText

data class TextDiffOp(
    val backspaces: Int,
    val insertText: String,
    val shouldResetBuffer: Boolean = false
)

/**
 * Thuật toán tính chênh lệch ký tự thời gian thực giúp gõ tiếng Việt có dấu
 * bằng Gboard / Laban Key mượt mà trên laptop Windows (không xung đột UniKey).
 */
class TextDiffEngine(private val sentinel: String = "\u200B") {
    private var lastValue: String = sentinel

    fun reset() {
        lastValue = sentinel
    }

    fun onTextChanged(rawNewValue: String, hasComposingSpan: Boolean): TextDiffOp {
        if (!rawNewValue.startsWith(sentinel)) {
            val inserted = rawNewValue
            lastValue = sentinel
            return TextDiffOp(
                backspaces = 1,
                insertText = inserted,
                shouldResetBuffer = true
            )
        }

        val prev = lastValue.removePrefix(sentinel)
        val curr = rawNewValue.removePrefix(sentinel)

        var lcp = 0
        val minLen = minOf(prev.length, curr.length)
        while (lcp < minLen && prev[lcp] == curr[lcp]) {
            lcp++
        }

        val bs = prev.length - lcp
        val ins = curr.substring(lcp)

        val endedWord = !hasComposingSpan && (curr.endsWith(" ") || curr.endsWith("\n") || curr.length > 28)
        lastValue = if (endedWord) sentinel else rawNewValue

        return TextDiffOp(
            backspaces = bs,
            insertText = ins,
            shouldResetBuffer = endedWord
        )
    }
}

class RealtimeTextBridge(
    private val editText: EditText,
    private val onBackspace: (Int) -> Unit,
    private val onText: (String) -> Unit,
    private val onEnter: () -> Unit
) {
    private val sentinel = "\u200B"
    private val engine = TextDiffEngine(sentinel)
    private var internalChange = false

    fun attach() {
        resetField()

        editText.setOnEditorActionListener { _, actionId, _ ->
            if (actionId == EditorInfo.IME_ACTION_SEND || actionId == EditorInfo.IME_ACTION_DONE) {
                onEnter()
                resetField()
                true
            } else {
                false
            }
        }

        editText.setOnKeyListener { _, keyCode, event ->
            if (event.action == KeyEvent.ACTION_DOWN) {
                when (keyCode) {
                    KeyEvent.KEYCODE_ENTER -> {
                        onEnter()
                        resetField()
                        return@setOnKeyListener true
                    }
                    KeyEvent.KEYCODE_DEL -> {
                        if (editText.text.toString() == sentinel) {
                            onBackspace(1)
                            return@setOnKeyListener true
                        }
                    }
                }
            }
            false
        }

        editText.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit

            override fun afterTextChanged(s: Editable?) {
                if (internalChange || s == null) return
                val text = s.toString()
                val hasComposing = BaseInputConnection.getComposingSpanStart(s) != -1
                val op = engine.onTextChanged(text, hasComposing)

                if (op.backspaces > 0) onBackspace(op.backspaces)
                if (op.insertText.isNotEmpty()) {
                    if (op.insertText == "\n") {
                        onEnter()
                    } else {
                        onText(op.insertText)
                    }
                }

                if (op.shouldResetBuffer) {
                    resetField()
                }
            }
        })
    }

    fun resetField() {
        internalChange = true
        engine.reset()
        editText.setText(sentinel)
        editText.setSelection(sentinel.length)
        internalChange = false
    }
}
