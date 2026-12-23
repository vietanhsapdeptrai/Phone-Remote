package com.phoneremote.app

import com.phoneremote.app.ui.TextDiffEngine
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class RealtimeTextDiffTest {

    @Test
    fun vietnameseTelexCompositionProducesExactText() {
        val engine = TextDiffEngine("\u200B")
        val simulatedLaptop = StringBuilder()

        fun applyStep(raw: String, composing: Boolean) {
            val op = engine.onTextChanged(raw, composing)
            repeat(op.backspaces) {
                if (simulatedLaptop.isNotEmpty()) simulatedLaptop.deleteCharAt(simulatedLaptop.length - 1)
            }
            simulatedLaptop.append(op.insertText)
        }

        // Gõ "tiếng " theo từng bước bộ gõ tiếng Việt
        applyStep("\u200Bt", true)
        applyStep("\u200Bti", true)
        applyStep("\u200Btie", true)
        applyStep("\u200Btiê", true)
        applyStep("\u200Btiến", true)
        applyStep("\u200Btiếng", true)
        applyStep("\u200Btiếng ", false)

        assertEquals("tiếng ", simulatedLaptop.toString())
    }

    @Test
    fun backspaceOnEmptyBufferSendsOneBackspace() {
        val engine = TextDiffEngine("\u200B")
        val op = engine.onTextChanged("", false)
        assertEquals(1, op.backspaces)
        assertEquals("", op.insertText)
        assertTrue(op.shouldResetBuffer)
    }
}
