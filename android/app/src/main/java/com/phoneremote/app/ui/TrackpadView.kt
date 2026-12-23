package com.phoneremote.app.ui

import android.content.Context
import android.util.AttributeSet
import android.view.MotionEvent
import android.view.View
import kotlin.math.abs
import kotlin.math.hypot

class TrackpadView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null
) : View(context, attrs) {

    interface Listener {
        fun onMove(dx: Double, dy: Double)
        fun onLeftClick()
        fun onRightClick()
        fun onLeftDragStart()
        fun onLeftDragEnd()
        fun onScroll(dx: Double, dy: Double)
        fun onAltTabStart()
        fun onAltTabNext()
        fun onAltTabPrev()
        fun onAltTabEnd()
        fun onWinTab()
    }

    var listener: Listener? = null
    var localSensitivity: Float = 1.0f

    private val density = resources.displayMetrics.density
    private val tapSlopPx = 10f * density
    private val altTabStepPx = 56f * density
    private val winTabThresholdPx = 56f * density

    private var maxPointers = 0
    private var downTime = 0L
    private var totalMove = 0f
    private var lastX = 0f
    private var lastY = 0f
    private var lastTwoX = 0f
    private var lastTwoY = 0f
    private var lastThreeX = 0f
    private var lastThreeY = 0f
    private var threeAccumX = 0f
    private var threeAccumY = 0f

    private var lastTapUpTime = 0L
    private var isDragging = false
    private var isAltTabbing = false
    private var winTabTriggered = false
    private var scrollRemX = 0f
    private var scrollRemY = 0f

    override fun onTouchEvent(event: MotionEvent): Boolean {
        val count = event.pointerCount
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                maxPointers = 1
                downTime = event.eventTime
                totalMove = 0f
                lastX = event.x
                lastY = event.y
                scrollRemX = 0f
                scrollRemY = 0f
                threeAccumX = 0f
                threeAccumY = 0f
                winTabTriggered = false

                if (event.eventTime - lastTapUpTime < 260L) {
                    isDragging = true
                    listener?.onLeftDragStart()
                }
                return true
            }

            MotionEvent.ACTION_POINTER_DOWN -> {
                if (isDragging) {
                    isDragging = false
                    listener?.onLeftDragEnd()
                }
                if (count > maxPointers) maxPointers = count
                if (count == 2) {
                    lastTwoX = avgX(event, 2)
                    lastTwoY = avgY(event, 2)
                } else if (count >= 3) {
                    lastThreeX = avgX(event, 3)
                    lastThreeY = avgY(event, 3)
                    threeAccumX = 0f
                    threeAccumY = 0f
                    winTabTriggered = false
                }
                return true
            }

            MotionEvent.ACTION_MOVE -> {
                when {
                    count >= 3 -> {
                        val cx = avgX(event, 3)
                        val cy = avgY(event, 3)
                        val dx = cx - lastThreeX
                        val dy = cy - lastThreeY
                        lastThreeX = cx
                        lastThreeY = cy
                        threeAccumX += dx
                        threeAccumY += dy
                        totalMove += hypot(dx, dy)

                        if (!isAltTabbing && !winTabTriggered &&
                            threeAccumY <= -winTabThresholdPx &&
                            abs(threeAccumY) > abs(threeAccumX) * 1.25f
                        ) {
                            winTabTriggered = true
                            listener?.onWinTab()
                        } else if (!winTabTriggered && !isAltTabbing &&
                            abs(threeAccumX) > altTabStepPx * 0.6f &&
                            abs(threeAccumX) > abs(threeAccumY)
                        ) {
                            isAltTabbing = true
                            listener?.onAltTabStart()
                            if (threeAccumX < 0) listener?.onAltTabPrev()
                            threeAccumX = 0f
                        } else if (isAltTabbing) {
                            while (threeAccumX >= altTabStepPx) {
                                listener?.onAltTabNext()
                                threeAccumX -= altTabStepPx
                            }
                            while (threeAccumX <= -altTabStepPx) {
                                listener?.onAltTabPrev()
                                threeAccumX += altTabStepPx
                            }
                        }
                    }

                    count == 2 && maxPointers == 2 -> {
                        val cx = avgX(event, 2)
                        val cy = avgY(event, 2)
                        val dx = cx - lastTwoX
                        val dy = cy - lastTwoY
                        lastTwoX = cx
                        lastTwoY = cy
                        totalMove += hypot(dx, dy)

                        if (totalMove > tapSlopPx) {
                            scrollRemX += dx / density * 3.8f
                            scrollRemY += dy / density * 4.5f
                            val sendX = scrollRemX.toInt()
                            val sendY = scrollRemY.toInt()
                            if (sendX != 0 || sendY != 0) {
                                scrollRemX -= sendX
                                scrollRemY -= sendY
                                listener?.onScroll((-sendX).toDouble(), sendY.toDouble())
                            }
                        }
                    }

                    count == 1 && (maxPointers == 1 || isDragging) -> {
                        val dx = event.x - lastX
                        val dy = event.y - lastY
                        lastX = event.x
                        lastY = event.y
                        totalMove += hypot(dx, dy)

                        val scale = (1.15f / density) * localSensitivity
                        val sendDx = (dx * scale).toDouble()
                        val sendDy = (dy * scale).toDouble()
                        if (abs(sendDx) > 0.01 || abs(sendDy) > 0.01) {
                            listener?.onMove(sendDx, sendDy)
                        }
                    }
                }
                return true
            }

            MotionEvent.ACTION_POINTER_UP -> {
                if (count == 2) {
                    val remainingIdx = if (event.actionIndex == 0) 1 else 0
                    lastX = event.getX(remainingIdx)
                    lastY = event.getY(remainingIdx)
                }
                return true
            }

            MotionEvent.ACTION_UP -> {
                val duration = event.eventTime - downTime
                if (isAltTabbing) {
                    isAltTabbing = false
                    listener?.onAltTabEnd()
                } else if (isDragging) {
                    isDragging = false
                    listener?.onLeftDragEnd()
                    if (totalMove < tapSlopPx && duration < 200L) {
                        listener?.onLeftClick()
                    }
                } else if (duration < 240L && totalMove < tapSlopPx) {
                    when (maxPointers) {
                        1 -> {
                            listener?.onLeftClick()
                            lastTapUpTime = event.eventTime
                        }
                        2 -> listener?.onRightClick()
                    }
                }
                maxPointers = 0
                return true
            }

            MotionEvent.ACTION_CANCEL -> {
                if (isDragging) {
                    isDragging = false
                    listener?.onLeftDragEnd()
                }
                if (isAltTabbing) {
                    isAltTabbing = false
                    listener?.onAltTabEnd()
                }
                maxPointers = 0
                return true
            }
        }
        return super.onTouchEvent(event)
    }

    private fun avgX(ev: MotionEvent, n: Int): Float {
        var s = 0f
        for (i in 0 until n) s += ev.getX(i)
        return s / n
    }

    private fun avgY(ev: MotionEvent, n: Int): Float {
        var s = 0f
        for (i in 0 until n) s += ev.getY(i)
        return s / n
    }
}
