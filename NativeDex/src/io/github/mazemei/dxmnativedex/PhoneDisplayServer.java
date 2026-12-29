package io.github.mazemei.dxmnativedex;

import android.os.Looper;
import android.os.SystemClock;
import android.system.Os;
import com.scrcpydex.server.Workarounds;
import java.io.*;
import java.net.*;
import java.nio.channels.FileLock;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.TimeUnit;

/** Phone-wide curtain control. Controller loss releases the panel independently of DeX's 30 s grace. */
public final class PhoneDisplayServer {
    public static final int PORT = 37126;
    public static final int CONTROLLER_TIMEOUT_MS = 4000;
    private static final String ROOT = "/data/local/tmp/dxm-github-curtain-";
    private static String token;
    private static File file(String suffix) { return new File(ROOT + token + suffix); }
    private static void write(String suffix, String value) throws IOException {
        try (FileOutputStream output = new FileOutputStream(file(suffix))) {
            output.write(value.getBytes(StandardCharsets.US_ASCII));
        }
    }
    private static String read(String suffix) throws IOException {
        try (FileInputStream input = new FileInputStream(file(suffix))) {
            byte[] bytes = new byte[128]; int count = input.read(bytes);
            return count < 0 ? "" : new String(bytes, 0, count, StandardCharsets.US_ASCII).trim();
        }
    }
    private static void emit(PrintWriter output, String value) {
        output.println("DXSC1|" + token + "|" + value); output.flush();
    }
    private static boolean alive(int pid) {
        try { Os.kill(pid, 0); return true; } catch (Exception gone) { return false; }
    }
    private static boolean ownProcess(int pid) {
        try (FileInputStream input = new FileInputStream("/proc/" + pid + "/cmdline")) {
            byte[] bytes = new byte[4096]; int n = input.read(bytes);
            String command = n < 0 ? "" : new String(bytes, 0, n, StandardCharsets.UTF_8);
            return command.contains(PhoneDisplayServer.class.getName()) && command.contains(token)
                && command.contains("serve");
        } catch (IOException gone) { return false; }
    }
    private static java.lang.Process child(String mode, String extra, File log) throws IOException {
        ProcessBuilder builder = new ProcessBuilder("/system/bin/app_process", "/",
            PhoneDisplayServer.class.getName(), mode, token, extra);
        if (!mode.equals("guard")) builder.redirectInput(new File("/dev/null"));
        return builder.redirectErrorStream(true).redirectOutput(log).start();
    }
    private static void launch() throws Exception {
        java.lang.Process process = child("serve", "0", file(".log"));
        long deadline = SystemClock.elapsedRealtime() + 5000;
        while (process.isAlive() && !file(".ready").isFile() && SystemClock.elapsedRealtime() < deadline)
            Thread.sleep(50);
        if (!file(".ready").isFile()) throw new IOException("Phone curtain owner did not start.");
        System.out.println("DXSC1|" + token + "|LAUNCHED|" + read(".ready"));
    }
    private static String line(InputStream input, ByteArrayOutputStream bytes) throws IOException {
        int c;
        while ((c = input.read()) != -1) {
            if (c == '\n') { String value = new String(bytes.toByteArray(), StandardCharsets.US_ASCII).trim(); bytes.reset(); return value; }
            if (bytes.size() >= 255) throw new IOException("Oversized curtain control message.");
            bytes.write(c);
        }
        return null;
    }
    private static void serve() throws Exception {
        Os.setsid();
        try (RandomAccessFile mutex = new RandomAccessFile(ROOT + "owner.lock", "rw");
             FileLock lock = mutex.getChannel().tryLock()) {
            if (lock == null) throw new IOException("Another phone curtain owner is still running.");
            final PhoneScreenCurtain curtain = new PhoneScreenCurtain(token);
            java.lang.Process guard = child("guard", Integer.toString(android.os.Process.myPid()), file(".guard.log"));
            PrintWriter guardPulse = new PrintWriter(guard.getOutputStream(), true);
            long guardDeadline = SystemClock.elapsedRealtime() + 3000;
            while (guard.isAlive() && !file(".guard-ready").isFile() && SystemClock.elapsedRealtime() < guardDeadline) Thread.sleep(25);
            if (!file(".guard-ready").isFile()) throw new IOException("Phone curtain recovery guard did not arm.");
            try (ServerSocket server = new ServerSocket()) {
                server.setReuseAddress(true);
                server.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), PORT));
                server.setSoTimeout(500);
                write(".ready", Integer.toString(android.os.Process.myPid()));
                long deadline = SystemClock.elapsedRealtime() + 8000;
                Socket client = null;
                String nativeToken=null;
                while (client == null && SystemClock.elapsedRealtime() < deadline) {
                    guardPulse.println("PING");
                    try {
                        Socket candidate = server.accept();
                        candidate.setSoTimeout(1000);
                        boolean accepted = false;
                        try {
                            String hello=line(candidate.getInputStream(),new ByteArrayOutputStream());
                            String prefix="DXSC1|"+token+"|ATTACH|";
                            if(hello!=null && hello.startsWith(prefix)) {
                                nativeToken=NativeIdentity.validate(hello.substring(prefix.length()));
                                accepted=true;
                            }
                        } catch (IOException | IllegalArgumentException rejected) { }
                        if (accepted) client = candidate; else candidate.close();
                    } catch (SocketTimeoutException wait) { }
                }
                if (client == null) return;
                try (Socket connection = client; Socket nativeOwner=new Socket()) {
                    nativeOwner.connect(new InetSocketAddress("127.0.0.1",NativeControlServer.PORT),1000);
                    nativeOwner.setSoTimeout(1500); nativeOwner.setTcpNoDelay(true);
                    PrintWriter check=new PrintWriter(new OutputStreamWriter(nativeOwner.getOutputStream(),StandardCharsets.US_ASCII),true);
                    BufferedReader answer=new BufferedReader(new InputStreamReader(nativeOwner.getInputStream(),StandardCharsets.US_ASCII));
                    check.println("CURTAIN "+nativeToken);
                    if(!"ACTIVE".equals(NativeControlServer.readLine(answer,16)))return;
                    connection.setSoTimeout(500); connection.setTcpNoDelay(true);
                    PrintWriter output = new PrintWriter(new OutputStreamWriter(connection.getOutputStream(), StandardCharsets.US_ASCII));
                    emit(output, "READY|3");
                    long lastMessage = SystemClock.elapsedRealtime();
                    ByteArrayOutputStream partial = new ByteArrayOutputStream();
                    while (SystemClock.elapsedRealtime() - lastMessage < CONTROLLER_TIMEOUT_MS) {
                        guardPulse.println("PING");
                        if (guardPulse.checkError()) throw new IOException("Phone curtain recovery guard disconnected.");
                        curtain.synchronize();
                        String command;
                        try { command = line(connection.getInputStream(), partial); } catch (SocketTimeoutException wait) { command=""; }
                        if (command == null) break;
                        check.println("CHECK");
                        if(!"ACTIVE".equals(NativeControlServer.readLine(answer,16)))break;
                        if("".equals(command))continue;
                        String[] fields = command.split("\\|", -1);
                        if (fields.length < 3 || !fields[0].equals("DXSC1") || !fields[1].equals(token)) break;
                        lastMessage = SystemClock.elapsedRealtime();
                        if (fields.length == 3 && fields[2].equals("PING")) {
                            emit(output, "PONG|" + (curtain.synchronize() ? "HIDDEN" : "SHOWN")); continue;
                        }
                        if (fields.length == 3 && fields[2].equals("STOP")) break;
                        if (fields.length != 5 || !fields[2].equals("SET") || !fields[3].matches("[0-9]{1,18}")
                            || !(fields[4].equals("HIDE") || fields[4].equals("SHOW"))) break;
                        String status, failure = "";
                        try {
                            if (fields[4].equals("HIDE")) {
                                status = curtain.hide() ? "HIDDEN" : "UNSUPPORTED";
                                if (!status.equals("HIDDEN")) curtain.show();
                            } else { curtain.showRequested(); status = "SHOWN"; }
                        } catch (Exception error) {
                            System.err.println("Screen curtain: " + error);
                            Throwable cause = error;
                            while (cause.getCause() != null && cause.getCause() != cause) cause = cause.getCause();
                            failure = (cause.getClass().getSimpleName() + ": " + String.valueOf(cause.getMessage()))
                                .replace('|', '/').replace(';', ',').replace('\n', ' ').replace('\r', ' ');
                            if (failure.length() > 160) failure = failure.substring(0, 160);
                            try { curtain.show(); }
                            catch (Exception releaseError) { throw new IOException("Could not release the curtain surface.", releaseError); }
                            status = "UNSUPPORTED";
                        }
                        emit(output, "ACK|" + fields[3] + "|" + status + "|" + curtain.diagnostic() +
                            (failure.isEmpty() ? "" : ";error=" + failure));
                    }
                }
            } finally {
                // Runs on EOF/timeout/exit. SurfaceControl client death also removes the surface.
                curtain.show(); write(".done", "1");
            }
        }
    }
    private static void guard(int pid) throws Exception {
        final java.util.concurrent.atomic.AtomicLong pulse = new java.util.concurrent.atomic.AtomicLong(SystemClock.elapsedRealtime());
        Thread reader = new Thread(() -> {
            try (BufferedReader input = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII))) {
                String line;
                while ((line = input.readLine()) != null) if (line.equals("PING")) pulse.set(SystemClock.elapsedRealtime());
            } catch (IOException ignored) { }
        }, "DXM curtain guard heartbeat");
        reader.setDaemon(true); reader.start();
        write(".guard-ready", "1");
        while (alive(pid) && !file(".done").isFile()) {
            if (!ownProcess(pid)) break;
            if (SystemClock.elapsedRealtime() - pulse.get() > 6000) {
                // Only the exact token-bearing child is eligible; never kill a Native DeX/other phone owner.
                if (ownProcess(pid)) android.os.Process.killProcess(pid);
                break;
            }
            Thread.sleep(250);
        }
        for (int i = 0; i < 20 && alive(pid) && ownProcess(pid); i++) Thread.sleep(50);
        // Death of the SurfaceControl client releases both objects. Never wake a panel from a stale marker.
        for (String suffix : new String[]{".pulse", ".ready", ".guard-ready", ".done"}) file(suffix).delete();
    }
    public static void main(String[] args) {
        try {
            if (args.length < 2 || android.os.Process.myUid() != 2000) throw new IllegalArgumentException("Expected selected-phone ADB shell.");
            token = NativeIdentity.validate(args[1]);
            Looper.prepareMainLooper(); Workarounds.apply();
            if (args[0].equals("launch")) launch();
            else if (args[0].equals("serve")) serve();
            else if (args[0].equals("guard") && args.length == 3) guard(Integer.parseInt(args[2]));
            else throw new IllegalArgumentException("Invalid phone curtain command.");
            System.exit(0);
        } catch (Throwable error) { error.printStackTrace(); System.exit(1); }
    }
}
