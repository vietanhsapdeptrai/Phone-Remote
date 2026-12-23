package com.phoneremote.app.net

import com.phoneremote.app.model.ActiveChannel
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeout
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.util.concurrent.TimeUnit

interface RemoteTransport {
    val channel: ActiveChannel
    fun send(json: String): Boolean
    fun close()
}

class WebSocketTransport private constructor(
    override val channel: ActiveChannel,
    private val ws: WebSocket
) : RemoteTransport {

    override fun send(json: String): Boolean = ws.send(json)

    override fun close() {
        runCatching { ws.close(1000, "bye") }
    }

    companion object {
        private val baseClient = OkHttpClient.Builder()
            .readTimeout(0, TimeUnit.MILLISECONDS)
            .pingInterval(15, TimeUnit.SECONDS)
            .build()

        suspend fun connect(
            url: String,
            channel: ActiveChannel,
            timeoutMs: Long,
            onMessage: (String) -> Unit,
            onClosed: (String?) -> Unit
        ): WebSocketTransport {
            val client = baseClient.newBuilder()
                .connectTimeout(timeoutMs, TimeUnit.MILLISECONDS)
                .build()

            val opened = CompletableDeferred<WebSocket>()
            val request = Request.Builder().url(url).build()

            val wsRef = client.newWebSocket(request, object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    if (!opened.isCompleted) opened.complete(webSocket)
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    onMessage(text)
                }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(1000, null)
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    if (!opened.isCompleted) {
                        opened.completeExceptionally(IllegalStateException("Đóng kết nối ($code): $reason"))
                    } else {
                        onClosed("WS đóng ($code): ${reason.ifBlank { "normal" }}")
                    }
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    val detail = "${t.javaClass.simpleName}: ${t.message ?: response?.code ?: "unknown"}"
                    if (!opened.isCompleted) {
                        opened.completeExceptionally(IllegalStateException(detail, t))
                    } else {
                        onClosed(detail)
                    }
                }
            })

            val ws = try {
                withTimeout(timeoutMs + 500L) { opened.await() }
            } catch (e: Throwable) {
                runCatching { wsRef.cancel() }
                throw e
            }

            return WebSocketTransport(channel, ws)
        }
    }
}
