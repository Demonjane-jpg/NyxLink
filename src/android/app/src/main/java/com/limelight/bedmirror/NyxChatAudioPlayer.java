package com.limelight.bedmirror;

import android.content.Context;
import android.content.SharedPreferences;
import android.media.AudioAttributes;
import android.media.AudioDeviceInfo;
import android.media.AudioFormat;
import android.media.AudioTrack;
import android.os.Build;

import com.limelight.binding.audio.AndroidAudioRenderer;

import okhttp3.Response;
import okhttp3.WebSocket;
import okhttp3.WebSocketListener;
import okio.ByteString;

/**
 * Receives 48 kHz stereo 16-bit PCM frames from the Windows Default Communications
 * endpoint (e.g. JBL Quantum610 Wireless Chat for Discord) over mTLS WebSocket
 * /v1/audio/chat and plays them alongside Sunshine's main game/media audio.
 */
public final class NyxChatAudioPlayer {
    private static final int SAMPLE_RATE = 48000;
    private static volatile NyxChatAudioPlayer activeInstance;

    private final Context context;
    private volatile WebSocket webSocket;
    private volatile AudioTrack track;
    private volatile boolean running;

    public NyxChatAudioPlayer(Context context) {
        this.context = context.getApplicationContext();
    }

    public static void syncVolumeAndRouting(Context context) {
        NyxChatAudioPlayer inst = activeInstance;
        if (inst != null) {
            inst.applyVolumeAndRouting();
        }
    }

    public synchronized void start(CompanionClient client) {
        stop();
        if (client == null) return;
        running = true;
        activeInstance = this;

        try {
            int minBuf = AudioTrack.getMinBufferSize(
                    SAMPLE_RATE,
                    AudioFormat.CHANNEL_OUT_STEREO,
                    AudioFormat.ENCODING_PCM_16BIT
            );
            int bufSize = Math.max(minBuf * 2, 7680);

            AudioAttributes attrs = new AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                    .build();

            AudioFormat format = new AudioFormat.Builder()
                    .setSampleRate(SAMPLE_RATE)
                    .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                    .build();

            AudioTrack.Builder builder = new AudioTrack.Builder()
                    .setAudioAttributes(attrs)
                    .setAudioFormat(format)
                    .setBufferSizeInBytes(bufSize)
                    .setTransferMode(AudioTrack.MODE_STREAM);

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                builder.setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY);
            }

            track = builder.build();
            applyVolumeAndRouting();
            track.play();
        } catch (Exception e) {
            stop();
            return;
        }

        webSocket = client.newWebSocket("audio/chat", new WebSocketListener() {
            @Override
            public void onMessage(WebSocket ws, ByteString bytes) {
                if (!running) return;
                AudioTrack t = track;
                if (t == null) return;
                byte[] pcm = bytes.toByteArray();
                if (pcm.length > 0) {
                    try {
                        t.write(pcm, 0, pcm.length, AudioTrack.WRITE_NON_BLOCKING);
                    } catch (Exception ignored) { }
                }
            }

            @Override
            public void onFailure(WebSocket ws, Throwable t, Response response) {
                // Keep quiet on normal disconnects or single-endpoint setups
            }
        });
    }

    public synchronized void applyVolumeAndRouting() {
        AudioTrack t = track;
        if (t == null) return;
        try {
            if (AndroidAudioRenderer.isPrivacyMuted()) {
                t.setVolume(0f);
                return;
            }
            SharedPreferences prefs = context.getSharedPreferences("bedmirror", Context.MODE_PRIVATE);
            boolean phoneAudio = prefs.getBoolean("phoneAudio", true);
            String routing = prefs.getString("audioRoutingMode", "both");
            if ("pcOnly".equalsIgnoreCase(routing)) {
                phoneAudio = false;
            }
            float vol = phoneAudio ? prefs.getFloat("phoneVolume", 1f) : 0f;
            t.setVolume(vol);

            boolean earpiece = "earpiece".equalsIgnoreCase(prefs.getString("phoneOutputMode", "speaker"));
            if (earpiece) {
                AudioDeviceInfo dev = AndroidAudioRenderer.findOutputDevice(context, AudioDeviceInfo.TYPE_BUILTIN_EARPIECE);
                if (dev != null) t.setPreferredDevice(dev);
            } else {
                t.setPreferredDevice(null);
            }
        } catch (Exception ignored) { }
    }

    public synchronized void stop() {
        running = false;
        if (activeInstance == this) {
            activeInstance = null;
        }
        if (webSocket != null) {
            try { webSocket.close(1000, "Stopped"); } catch (Exception ignored) { }
            webSocket = null;
        }
        if (track != null) {
            try { track.stop(); } catch (Exception ignored) { }
            try { track.release(); } catch (Exception ignored) { }
            track = null;
        }
    }
}
