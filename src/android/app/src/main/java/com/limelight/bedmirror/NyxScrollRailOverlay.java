package com.limelight.bedmirror;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Shader;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

/**
 * Hideable right-side vertical scroll bar for YouTube Shorts, TikTok, Reels, and scrolling.
 * Lives strictly on the Android overlay (in the phone's right edge / black margin, never on the PC screen)
 * and automatically follows portrait/landscape rotation.
 *
 * - Drag up/down along the rail to scroll smoothly.
 * - Tap ▲ / ▼ to step to previous/next Short/TikTok.
 * - Hold down the middle 2x pill to hold Left Mouse Button on the video (native 2x speed on YouTube/TikTok).
 * - Tap the small edge tab to collapse/expand without opening any menu.
 */
public final class NyxScrollRailOverlay extends LinearLayout {
    public interface Listener {
        boolean canControl();
        void onScrollDelta(short highResScrollDelta);
        void onHold2xStart();
        void onHold2xEnd();
        void onCollapsedChanged(boolean collapsed);
    }

    private final Listener listener;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final int touchSlop;
    private final LinearLayout railCard;
    private final TextView collapseTab;
    private final RailTrackView trackView;
    private boolean collapsed = false;
    private boolean holding2x = false;

    public NyxScrollRailOverlay(Context context, Listener listener) {
        super(context);
        this.listener = listener;
        this.touchSlop = ViewConfiguration.get(context).getScaledTouchSlop();
        setOrientation(HORIZONTAL);
        setGravity(Gravity.CENTER_VERTICAL);
        setClipChildren(false);
        setClipToPadding(false);

        collapseTab = new TextView(context) {
            private final Paint bg = new Paint(Paint.ANTI_ALIAS_FLAG);
            private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
            private final RectF r = new RectF();
            @Override protected void onDraw(Canvas canvas) {
                r.set(dp(1), dp(1), getWidth() - dp(1), getHeight() - dp(1));
                bg.setColor(0xAA0A1026);
                bg.setStyle(Paint.Style.FILL);
                canvas.drawRoundRect(r, dp(10), dp(10), bg);
                stroke.setColor(0x8800E5FF);
                stroke.setStyle(Paint.Style.STROKE);
                stroke.setStrokeWidth(dp(1.2f));
                canvas.drawRoundRect(r, dp(10), dp(10), stroke);
                super.onDraw(canvas);
            }
        };
        collapseTab.setText("›");
        collapseTab.setTextColor(0xFF38BDF8);
        collapseTab.setTextSize(16f);
        collapseTab.setGravity(Gravity.CENTER);
        collapseTab.setPadding(dp(4), dp(10), dp(4), dp(10));
        collapseTab.setContentDescription("Hide or show vertical scroll bar");
        collapseTab.setOnClickListener(v -> setCollapsed(!collapsed));

        railCard = new LinearLayout(context) {
            private final Paint bg = new Paint(Paint.ANTI_ALIAS_FLAG);
            private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
            private final RectF r = new RectF();
            @Override protected void onDraw(Canvas canvas) {
                float pad = dp(1.2f);
                r.set(pad, pad, getWidth() - pad, getHeight() - pad);
                bg.setStyle(Paint.Style.FILL);
                bg.setColor(0xCC070B1E);
                canvas.drawRoundRect(r, dp(20), dp(20), bg);
                stroke.setStyle(Paint.Style.STROKE);
                stroke.setStrokeWidth(dp(1.4f));
                stroke.setShader(new LinearGradient(0, r.top, 0, r.bottom,
                        0x9900E5FF, 0x99A855F7, Shader.TileMode.CLAMP));
                canvas.drawRoundRect(r, dp(20), dp(20), stroke);
                super.onDraw(canvas);
            }
        };
        railCard.setOrientation(VERTICAL);
        railCard.setGravity(Gravity.CENTER_HORIZONTAL);
        railCard.setWillNotDraw(false);
        railCard.setPadding(dp(4), dp(8), dp(4), dp(8));

        TextView upBtn = makeArrowButton(context, "▲", (short) 240);
        TextView downBtn = makeArrowButton(context, "▼", (short) -240);

        trackView = new RailTrackView(context);
        LinearLayout.LayoutParams trackLp = new LinearLayout.LayoutParams(dp(38), dp(168));
        trackLp.setMargins(0, dp(4), 0, dp(4));

        railCard.addView(upBtn, new LinearLayout.LayoutParams(dp(38), dp(34)));
        railCard.addView(trackView, trackLp);
        railCard.addView(downBtn, new LinearLayout.LayoutParams(dp(38), dp(34)));

        LinearLayout.LayoutParams tabLp = new LinearLayout.LayoutParams(dp(22), dp(48));
        tabLp.setMargins(0, 0, dp(2), 0);
        addView(collapseTab, tabLp);
        addView(railCard, new LinearLayout.LayoutParams(dp(46), LayoutParams.WRAP_CONTENT));
    }

    private TextView makeArrowButton(Context context, String symbol, short delta) {
        TextView tv = new TextView(context);
        tv.setText(symbol);
        tv.setTextColor(0xFFE2E8F0);
        tv.setTextSize(13f);
        tv.setGravity(Gravity.CENTER);
        tv.setOnClickListener(v -> {
            if (listener.canControl()) listener.onScrollDelta(delta);
        });
        return tv;
    }

    public boolean isCollapsed() {
        return collapsed;
    }

    public boolean isExpandedAndVisible() {
        return getVisibility() == VISIBLE && !collapsed;
    }

    public void setCollapsed(boolean value) {
        collapsed = value;
        releaseHold2x();
        railCard.setVisibility(collapsed ? GONE : VISIBLE);
        collapseTab.setText(collapsed ? "‹" : "›");
        listener.onCollapsedChanged(collapsed);
    }

    public void releaseHold2x() {
        handler.removeCallbacksAndMessages(null);
        if (holding2x) {
            holding2x = false;
            listener.onHold2xEnd();
            trackView.invalidate();
        }
    }

    public FrameLayout.LayoutParams createOverlayLayoutParams() {
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(
                LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT,
                Gravity.END | Gravity.CENTER_VERTICAL
        );
        lp.setMargins(0, 0, dp(4), 0);
        return lp;
    }

    private int dp(float value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private final class RailTrackView extends View {
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint textPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final RectF trackRect = new RectF();
        private final RectF thumbRect = new RectF();
        private float downY, lastY, thumbOffsetY;
        private boolean draggingScroll, inMiddleZone;

        private final Runnable startHold2x = () -> {
            if (!draggingScroll && inMiddleZone && listener.canControl()) {
                holding2x = true;
                listener.onHold2xStart();
                invalidate();
            }
        };

        RailTrackView(Context context) {
            super(context);
            textPaint.setTextAlign(Paint.Align.CENTER);
            textPaint.setTextSize(dp(11.5f));
            textPaint.setFakeBoldText(true);
        }

        @Override
        protected void onDraw(Canvas canvas) {
            float cx = getWidth() / 2f;
            float cy = getHeight() / 2f;

            // Vertical rail groove
            trackRect.set(cx - dp(3), dp(6), cx + dp(3), getHeight() - dp(6));
            paint.setStyle(Paint.Style.FILL);
            paint.setShader(null);
            paint.setColor(0x4438BDF8);
            canvas.drawRoundRect(trackRect, dp(3), dp(3), paint);

            // Middle 2x hold / scroll thumb pill
            float thumbW = dp(32);
            float thumbH = dp(46);
            float thumbY = Math.max(dp(4), Math.min(getHeight() - thumbH - dp(4), cy - thumbH / 2f + thumbOffsetY));
            thumbRect.set(cx - thumbW / 2f, thumbY, cx + thumbW / 2f, thumbY + thumbH);

            paint.setStyle(Paint.Style.FILL);
            if (holding2x) {
                paint.setShader(new LinearGradient(thumbRect.left, thumbRect.top, thumbRect.right, thumbRect.bottom,
                        0xFF00E5FF, 0xFFA855F7, Shader.TileMode.CLAMP));
            } else {
                paint.setShader(null);
                paint.setColor(0xEE172554);
            }
            canvas.drawRoundRect(thumbRect, dp(14), dp(14), paint);

            paint.setShader(null);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeWidth(dp(holding2x ? 2f : 1.3f));
            paint.setColor(holding2x ? 0xFFFFFFFF : 0xCC00E5FF);
            canvas.drawRoundRect(thumbRect, dp(14), dp(14), paint);

            textPaint.setColor(holding2x ? 0xFF020617 : 0xFFE0F2FE);
            float textY = thumbRect.centerY() - ((textPaint.descent() + textPaint.ascent()) / 2f);
            canvas.drawText("2x", thumbRect.centerX(), textY, textPaint);
        }

        @Override
        public boolean onTouchEvent(MotionEvent e) {
            int action = e.getActionMasked();
            float y = e.getY();
            float cy = getHeight() / 2f;

            if (action == MotionEvent.ACTION_DOWN) {
                downY = lastY = y;
                thumbOffsetY = 0f;
                draggingScroll = false;
                inMiddleZone = Math.abs(y - cy) <= dp(36);
                if (inMiddleZone && listener.canControl()) {
                    handler.postDelayed(startHold2x, 180);
                }
                getParent().requestDisallowInterceptTouchEvent(true);
                invalidate();
                return true;
            }

            if (action == MotionEvent.ACTION_MOVE) {
                if (holding2x) {
                    return true;
                }
                if (!draggingScroll && Math.abs(y - downY) > touchSlop) {
                    draggingScroll = true;
                    handler.removeCallbacks(startHold2x);
                }
                if (draggingScroll && listener.canControl()) {
                    float dy = y - lastY;
                    thumbOffsetY = Math.max(-dp(52), Math.min(dp(52), y - cy));
                    // Dragging down scrolls down (negative wheel delta), dragging up scrolls up (positive)
                    short delta = (short) Math.max(-360, Math.min(360, Math.round(-dy * 4.5f)));
                    if (delta != 0) listener.onScrollDelta(delta);
                    invalidate();
                }
                lastY = y;
                return true;
            }

            if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                handler.removeCallbacks(startHold2x);
                if (holding2x) {
                    releaseHold2x();
                }
                thumbOffsetY = 0f;
                draggingScroll = false;
                inMiddleZone = false;
                invalidate();
                return true;
            }
            return super.onTouchEvent(e);
        }
    }
}
