package com.phoneremote.app

import com.phoneremote.app.model.ActiveChannel
import com.phoneremote.app.net.RemoteTransport
import com.phoneremote.app.net.isPongPayload
import com.phoneremote.app.net.probeTransportAlive
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectionProbeTest {

    private class FakeTransport(private val onSend: (String) -> Boolean) : RemoteTransport {
        override val channel = ActiveChannel.LAN
        override fun send(json: String): Boolean = onSend(json)
        override fun close() = Unit
    }

    @Test
    fun pongPayloadMatchesValidServerResponse() {
        assertTrue(isPongPayload("""{"t":"pong"}"""))
        assertTrue(isPongPayload("""{"t": "pong", "hostName": null}"""))
        assertFalse(isPongPayload("""{"t":"auth_ok"}"""))
    }

    @Test
    fun probeSucceedsWhenPongArrivesBeforeTimeout() = runBlocking {
        val pong = CompletableDeferred<Unit>()
        val transport = FakeTransport { json ->
            assertTrue(json.contains("ping"))
            pong.complete(Unit)
            true
        }
        assertTrue(probeTransportAlive(transport, pong, timeoutMs = 500L))
    }

    @Test
    fun probeFailsOnTimeoutOrSendFailure() = runBlocking {
        val neverPong = CompletableDeferred<Unit>()
        val deadTransport = FakeTransport { true }
        assertFalse(probeTransportAlive(deadTransport, neverPong, timeoutMs = 60L))

        val brokenTransport = FakeTransport { false }
        assertFalse(probeTransportAlive(brokenTransport, CompletableDeferred(), timeoutMs = 500L))
    }
}
