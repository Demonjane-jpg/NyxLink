package com.limelight.bedmirror;

import android.Manifest;
import android.content.Context;
import android.content.pm.PackageManager;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.media.audiofx.AcousticEchoCanceler;
import android.media.audiofx.NoiseSuppressor;
import android.os.Build;
import okhttp3.Response;
import okhttp3.WebSocket;
import okhttp3.WebSocketListener;
import okio.ByteString;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Manages low-latency phone microphone capture via AudioRecord and streams
 * 16-bit PCM over a mutual-TLS authenticated WebSocket to the NyxLink Windows
 * Companion service (which feeds it into VB-Audio Virtual Cable for Discord).
 */
public final class NyxMicManager {

    public interface MicStatusListener {
        void onStatusChanged(String status, boolean isStreaming);
    }

    public static final int SAMPLE_RATE = 48000;
    public static final int CHANNEL_CONFIG = AudioFormat.CHANNEL_IN_MONO;
    public static final int AUDIO_FORMAT = AudioFormat.ENCODING_PCM_16BIT;

    private static volatile NyxMicManager instance;

    public static NyxMicManager getInstance() {
        if (instance == null) {
            synchronized (NyxMicManager.class) {
                if (instance == null) {
                    instance = new NyxMicManager();
                }
            }
        }
        return instance;
    }

    private final AtomicBoolean streaming = new AtomicBoolean(false);
    private final AtomicBoolean muted = new AtomicBoolean(false);
    private volatile float gain = 1.0f;
    private AudioRecord audioRecord;
    private AcousticEchoCanceler echoCanceler;
    private NoiseSuppressor noiseSuppressor;
    private Thread captureThread;
    private WebSocket webSocket;
    private MicStatusListener statusListener;

    private NyxMicManager() {}

    public void setStatusListener(MicStatusListener listener) {
        this.statusListener = listener;
    }

    public boolean isStreaming() {
        return streaming.get();
    }

    public boolean isMuted() {
        return muted.get();
    }

    public void setMuted(boolean mute) {
        muted.set(mute);
    }

    public float getGain() {
        return gain;
    }

    public void setGain(float gain) {
        this.gain = Math.max(0.1f, Math.min(2.0f, gain));
    }

    public static boolean hasPermission(Context context) {
        if (context == null) return false;
        if (Build.VERSION.SDK_INT >= 23) {
            return context.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED;
        }
        return true;
    }

    public synchronized void startStreaming(Context context, CompanionClient client) {
        if (streaming.get()) return;

        if (!hasPermission(context)) {
            notifyStatus("Microphone permission required", false);
            return;
        }

        if (client == null) {
            notifyStatus("PC companion not connected", false);
            return;
        }

        int minBufferSize = AudioRecord.getMinBufferSize(SAMPLE_RATE, CHANNEL_CONFIG, AUDIO_FORMAT);
        if (minBufferSize <= 0) {
            minBufferSize = 3840;
        }
        int bufferSize = Math.max(minBufferSize * 2, 3840);

        try {
            // Prefer VOICE_COMMUNICATION for noise suppression and echo cancellation; fallback to MIC
            try {
                audioRecord = new AudioRecord(
                        MediaRecorder.AudioSource.VOICE_COMMUNICATION,
                        SAMPLE_RATE,
                        CHANNEL_CONFIG,
                        AUDIO_FORMAT,
                        bufferSize
                );
            } catch (Exception e) {
                audioRecord = new AudioRecord(
                        MediaRecorder.AudioSource.MIC,
                        SAMPLE_RATE,
                        CHANNEL_CONFIG,
                        AUDIO_FORMAT,
                        bufferSize
                );
            }

            if (audioRecord.getState() != AudioRecord.STATE_INITIALIZED) {
                audioRecord.release();
                audioRecord = null;
                notifyStatus("Failed to initialize microphone hardware", false);
                return;
            }

            try {
                int sessionId = audioRecord.getAudioSessionId();
                if (AcousticEchoCanceler.isAvailable()) {
                    echoCanceler = AcousticEchoCanceler.create(sessionId);
                    if (echoCanceler != null) echoCanceler.setEnabled(true);
                }
                if (NoiseSuppressor.isAvailable()) {
                    noiseSuppressor = NoiseSuppressor.create(sessionId);
                    if (noiseSuppressor != null) noiseSuppressor.setEnabled(true);
                }
            } catch (Exception ignored) { }

            webSocket = client.newWebSocket("mic/stream", new WebSocketListener() {
                @Override
                public void onOpen(WebSocket ws, Response response) {
                    notifyStatus("Streaming to PC (Discord ready)", true);
                }

                @Override
                public void onFailure(WebSocket ws, Throwable t, Response response) {
                    notifyStatus("Mic stream disconnected: " + (t != null ? t.getMessage() : "unknown"), false);
                    stopStreaming();
                }

                @Override
                public void onClosed(WebSocket ws, int code, String reason) {
                    notifyStatus("Mic stream closed", false);
                    stopStreaming();
                }
            });

            streaming.set(true);
            audioRecord.startRecording();

            captureThread = new Thread(this::recordLoop, "NyxLink-MicCapture");
            captureThread.setPriority(Thread.MAX_PRIORITY);
            captureThread.start();

            notifyStatus("Connecting microphone to PC...", true);
        } catch (Exception e) {
            stopStreaming();
            notifyStatus("Error starting microphone: " + e.getMessage(), false);
        }
    }

    private void recordLoop() {
        int chunkSize = 1920; // 20ms @ 48kHz 16-bit mono
        byte[] buffer = new byte[chunkSize];

        while (streaming.get()) {
            if (audioRecord == null) break;
            int read = audioRecord.read(buffer, 0, chunkSize);
            if (read > 0) {
                if (muted.get()) {
                    // Send zeroed PCM to keep the audio clock steady without static
                    java.util.Arrays.fill(buffer, 0, read, (byte) 0);
                } else if (Math.abs(gain - 1.0f) > 0.05f) {
                    applyGain(buffer, read, gain);
                }

                if (webSocket != null) {
                    webSocket.send(ByteString.of(buffer, 0, read));
                }
            } else if (read < 0) {
                try { Thread.sleep(10); } catch (InterruptedException ignored) {}
            }
        }
    }

    private static void applyGain(byte[] buffer, int length, float factor) {
        for (int i = 0; i < length - 1; i += 2) {
            short sample = (short) ((buffer[i] & 0xFF) | (buffer[i + 1] << 8));
            int scaled = Math.round(sample * factor);
            scaled = Math.max(Short.MIN_VALUE, Math.min(Short.MAX_VALUE, scaled));
            buffer[i] = (byte) (scaled & 0xFF);
            buffer[i + 1] = (byte) ((scaled >> 8) & 0xFF);
        }
    }

    public synchronized void stopStreaming() {
        streaming.set(false);
        if (captureThread != null) {
            captureThread.interrupt();
            captureThread = null;
        }
        if (echoCanceler != null) {
            try { echoCanceler.release(); } catch (Exception ignored) {}
            echoCanceler = null;
        }
        if (noiseSuppressor != null) {
            try { noiseSuppressor.release(); } catch (Exception ignored) {}
            noiseSuppressor = null;
        }
        if (audioRecord != null) {
            try {
                if (audioRecord.getRecordingState() == AudioRecord.RECORDSTATE_RECORDING) {
                    audioRecord.stop();
                }
                audioRecord.release();
            } catch (Exception ignored) {}
            audioRecord = null;
        }
        if (webSocket != null) {
            try {
                webSocket.close(1000, "User stopped stream");
            } catch (Exception ignored) {}
            webSocket = null;
        }
        notifyStatus("Microphone inactive", false);
    }

    private void notifyStatus(String status, boolean isStreaming) {
        MicStatusListener listener = this.statusListener;
        if (listener != null) {
            listener.onStatusChanged(status, isStreaming);
        }
    }
}
