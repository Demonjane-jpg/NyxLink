package com.limelight.bedmirror;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Shader;
import android.view.Gravity;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

/**
 * Floating collapsible Bed Remote mini-bar for controlling video playback without
 * touching the remote screen or triggering mouse-hover overlays.
 */
public final class NyxBedRemoteOverlay extends LinearLayout {
    public interface Actions {
        void onRewind();
        void onPlayPause();
        void onForward();
        void onVolumeDown();
        void onVolumeUp();
        void onMute();
        void onFullscreen();
        void onHide();
    }

    private final Paint bg = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF rect = new RectF();

    public NyxBedRemoteOverlay(Context context, Actions actions) {
        super(context);
        setOrientation(HORIZONTAL);
        setGravity(Gravity.CENTER_VERTICAL);
        setWillNotDraw(false);
        setPadding(dp(8), dp(6), dp(8), dp(6));

        addView(makeBtn(context, "−10s", actions::onRewind));
        addView(makeBtn(context, "⏯", actions::onPlayPause));
        addView(makeBtn(context, "+10s", actions::onForward));
        addView(makeBtn(context, "Vol−", actions::onVolumeDown));
        addView(makeBtn(context, "Vol+", actions::onVolumeUp));
        addView(makeBtn(context, "Mute", actions::onMute));
        addView(makeBtn(context, "Full", actions::onFullscreen));
        addView(makeBtn(context, "✕", actions::onHide));
    }

    private TextView makeBtn(Context context, String label, Runnable action) {
        TextView tv = new TextView(context);
        tv.setText(label);
        tv.setTextColor(0xFFE2E8F0);
        tv.setTextSize(12.5f);
        tv.setGravity(Gravity.CENTER);
        tv.setPadding(dp(9), dp(7), dp(9), dp(7));
        tv.setOnClickListener(v -> action.run());
        return tv;
    }

    public FrameLayout.LayoutParams createOverlayLayoutParams() {
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(
                LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL
        );
        lp.setMargins(dp(8), 0, dp(8), dp(14));
        return lp;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        float pad = dp(1.2f);
        rect.set(pad, pad, getWidth() - pad, getHeight() - pad);
        bg.setStyle(Paint.Style.FILL);
        bg.setColor(0xE6070B1E);
        canvas.drawRoundRect(rect, dp(18), dp(18), bg);
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeWidth(dp(1.4f));
        stroke.setShader(new LinearGradient(rect.left, 0, rect.right, 0,
                0xBB00E5FF, 0xBBA855F7, Shader.TileMode.CLAMP));
        canvas.drawRoundRect(rect, dp(18), dp(18), stroke);
        super.onDraw(canvas);
    }

    private int dp(float value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
