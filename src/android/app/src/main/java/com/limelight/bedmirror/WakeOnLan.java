package com.limelight.bedmirror;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;

public final class WakeOnLan {
    private WakeOnLan() {}

    public static byte[] buildMagicPacket(String macAddress) {
        if (macAddress == null) throw new IllegalArgumentException("Missing MAC address");
        String cleaned = macAddress.trim().replace("-", ":").replace(".", ":");
        String[] hex = cleaned.split(":");
        if (hex.length != 6) throw new IllegalArgumentException("Invalid MAC address: " + macAddress);
        byte[] mac = new byte[6];
        for (int i = 0; i < 6; i++) {
            mac[i] = (byte) Integer.parseInt(hex[i], 16);
        }
        byte[] packet = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++) packet[i] = (byte) 0xFF;
        for (int i = 6; i < packet.length; i += 6) {
            System.arraycopy(mac, 0, packet, i, 6);
        }
        return packet;
    }

    public static void send(String macAddress, String pcIp) throws Exception {
        byte[] bytes = buildMagicPacket(macAddress);
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.setBroadcast(true);
            InetAddress globalBroadcast = InetAddress.getByName("255.255.255.255");
            socket.send(new DatagramPacket(bytes, bytes.length, globalBroadcast, 9));
            if (pcIp != null && !pcIp.isEmpty()) {
                String[] octets = pcIp.trim().split("\\.");
                if (octets.length == 4) {
                    InetAddress subnetBroadcast = InetAddress.getByName(octets[0] + "." + octets[1] + "." + octets[2] + ".255");
                    socket.send(new DatagramPacket(bytes, bytes.length, subnetBroadcast, 9));
                }
            }
        }
    }
}
