package com.limelight.bedmirror;

import android.app.Activity;
import android.app.DownloadManager;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.HttpURLConnection;
import java.net.URL;

public final class UpdateChecker {
    private static final String LATEST_RELEASE_API = "https://api.github.com/repos/Demonjane-jpg/NyxLink/releases/latest";

    public static final class UpdateInfo {
        public final String version;
        public final String apkUrl;
        public final String releaseUrl;

        public UpdateInfo(String version, String apkUrl, String releaseUrl) {
            this.version = version;
            this.apkUrl = apkUrl;
            this.releaseUrl = releaseUrl;
        }
    }

    public interface Callback {
        void onUpdateAvailable(UpdateInfo info);
    }

    private UpdateChecker() {}

    public static boolean isNewerVersion(String latestTag, String currentVersion) {
        if (latestTag == null || currentVersion == null) return false;
        int[] latest = parseVersion(latestTag);
        int[] current = parseVersion(currentVersion);
        if (latest == null || current == null) return false;
        for (int i = 0; i < 3; i++) {
            if (latest[i] > current[i]) return true;
            if (latest[i] < current[i]) return false;
        }
        return false;
    }

    private static int[] parseVersion(String raw) {
        String s = raw.trim();
        if (s.startsWith("v") || s.startsWith("V")) s = s.substring(1);
        int dash = s.indexOf('-');
        if (dash >= 0) s = s.substring(0, dash);
        String[] parts = s.split("\\.");
        if (parts.length == 0) return null;
        try {
            int major = Integer.parseInt(parts[0]);
            int minor = parts.length > 1 ? Integer.parseInt(parts[1]) : 0;
            int patch = parts.length > 2 ? Integer.parseInt(parts[2]) : 0;
            return new int[]{major, minor, patch};
        } catch (NumberFormatException e) {
            return null;
        }
    }

    public static void checkForUpdate(Activity activity, Callback callback) {
        if (activity == null || callback == null) return;
        new Thread(() -> {
            HttpURLConnection conn = null;
            try {
                String currentVersion = activity.getPackageManager()
                        .getPackageInfo(activity.getPackageName(), 0).versionName;
                URL url = new URL(LATEST_RELEASE_API);
                conn = (HttpURLConnection) url.openConnection();
                conn.setRequestMethod("GET");
                conn.setConnectTimeout(6000);
                conn.setReadTimeout(6000);
                conn.setRequestProperty("User-Agent", "NyxLink-Android/" + currentVersion);
                conn.setRequestProperty("Accept", "application/vnd.github+json");

                if (conn.getResponseCode() != 200) return;

                StringBuilder sb = new StringBuilder();
                try (BufferedReader reader = new BufferedReader(new InputStreamReader(conn.getInputStream()))) {
                    String line;
                    while ((line = reader.readLine()) != null) sb.append(line);
                }

                JSONObject root = new JSONObject(sb.toString());
                String tag = root.optString("tag_name", "");
                if (!isNewerVersion(tag, currentVersion)) return;

                String releaseUrl = root.optString("html_url", "https://github.com/Demonjane-jpg/NyxLink/releases/latest");
                String apkUrl = releaseUrl;
                JSONArray assets = root.optJSONArray("assets");
                if (assets != null) {
                    for (int i = 0; i < assets.length(); i++) {
                        JSONObject asset = assets.optJSONObject(i);
                        if (asset == null) continue;
                        String name = asset.optString("name", "");
                        String dl = asset.optString("browser_download_url", "");
                        if ("NyxLink-Android.apk".equalsIgnoreCase(name) && !dl.isEmpty()) {
                            apkUrl = dl;
                            break;
                        }
                    }
                }

                UpdateInfo info = new UpdateInfo(tag, apkUrl, releaseUrl);
                activity.runOnUiThread(() -> {
                    if (!activity.isFinishing() && !activity.isDestroyed()) {
                        callback.onUpdateAvailable(info);
                    }
                });
            } catch (Exception ignored) {
            } finally {
                if (conn != null) conn.disconnect();
            }
        }).start();
    }

    public static void downloadUpdate(Activity activity, UpdateInfo info) {
        if (activity == null || info == null) return;
        try {
            if (info.apkUrl != null && info.apkUrl.toLowerCase().endsWith(".apk")) {
                DownloadManager dm = (DownloadManager) activity.getSystemService(Context.DOWNLOAD_SERVICE);
                if (dm != null) {
                    String safeTag = info.version.replaceAll("[^a-zA-Z0-9._-]", "");
                    String fileName = "NyxLink-" + safeTag + ".apk";
                    DownloadManager.Request req = new DownloadManager.Request(Uri.parse(info.apkUrl));
                    req.setTitle("NyxLink " + info.version);
                    req.setDescription("Downloading NyxLink update...");
                    req.setMimeType("application/vnd.android.package-archive");
                    req.setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
                    req.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, fileName);
                    final long downloadId = dm.enqueue(req);
                    final Context appCtx = activity.getApplicationContext();
                    BroadcastReceiver onComplete = new BroadcastReceiver() {
                        @Override
                        public void onReceive(Context ctx, Intent intent) {
                            long id = intent.getLongExtra(DownloadManager.EXTRA_DOWNLOAD_ID, -1L);
                            if (id != downloadId) return;
                            try { appCtx.unregisterReceiver(this); } catch (Exception ignored) { }
                            try {
                                Uri apkUri = dm.getUriForDownloadedFile(downloadId);
                                if (apkUri != null) {
                                    Intent install = new Intent(Intent.ACTION_VIEW);
                                    install.setDataAndType(apkUri, "application/vnd.android.package-archive");
                                    install.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
                                    appCtx.startActivity(install);
                                }
                            } catch (Exception ignored) { }
                        }
                    };
                    IntentFilter filter = new IntentFilter(DownloadManager.ACTION_DOWNLOAD_COMPLETE);
                    if (Build.VERSION.SDK_INT >= 33) {
                        appCtx.registerReceiver(onComplete, filter, Context.RECEIVER_EXPORTED);
                    } else {
                        appCtx.registerReceiver(onComplete, filter);
                    }
                    Toast.makeText(activity, "Downloading NyxLink " + info.version + "... Installer will open automatically when finished.", Toast.LENGTH_LONG).show();
                    return;
                }
            }
            Intent browserIntent = new Intent(Intent.ACTION_VIEW, Uri.parse(info.apkUrl != null ? info.apkUrl : info.releaseUrl));
            activity.startActivity(browserIntent);
        } catch (Exception e) {
            try {
                activity.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(info.releaseUrl)));
            } catch (Exception ignored) { }
        }
    }
}
