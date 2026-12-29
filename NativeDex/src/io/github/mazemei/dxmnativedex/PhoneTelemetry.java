package io.github.mazemei.dxmnativedex;

import java.io.*;
import java.util.*;
import java.util.concurrent.TimeUnit;

/** Separate app_process entry point. No display, network listener or settings changes. */
public final class PhoneTelemetry {
    private static volatile long ping = System.nanoTime();
    private static final List<File> zones = new ArrayList<>();
    private static final List<Integer> groups = new ArrayList<>();
    private static String read(File f) throws IOException {
        try (BufferedReader in = new BufferedReader(new FileReader(f))) { return in.readLine().trim(); }
    }
    private static void discover() {
        File[] dirs = new File("/sys/class/thermal").listFiles();
        if (dirs == null) return;
        for (File dir : dirs) {
            if (!dir.getName().startsWith("thermal_zone")) continue;
            try {
                String n = read(new File(dir,"type")).toLowerCase(Locale.ROOT);
                if (!n.matches("(cpu|gpuss|gpu|ddr)(-?[0-9]+)*")) continue;
                zones.add(new File(dir,"temp"));
                groups.add(n.startsWith("cpu") ? 0 : n.startsWith("gpu") ? 1 : 2);
            } catch (Exception ignored) { }
        }
    }
    private static void parse(InputStream stream,Map<String,Integer> fields) throws IOException {
        try (BufferedReader in = new BufferedReader(new InputStreamReader(stream))) {
            String line;
            while ((line = in.readLine()) != null) {
                int pos = line.indexOf(':');
                if (pos < 1 || pos > 28) continue;
                String key = line.substring(0,pos).trim();
                if (fields.containsKey(key) && fields.get(key)==null) {
                    try { fields.put(key,Integer.valueOf(line.substring(pos+1).trim())); }
                    catch (NumberFormatException ignored) { }
                }
            }
        }
    }
    // Use the shell process's existing Binder access. No app permission or
    // network listener. Drain the pipe while the remote service writes.
    private static final Set<String> fallback = new HashSet<>();
    private static void dump(String service, Map<String,Integer> fields) {
        if (!fallback.contains(service)) {
            try {
                android.os.IBinder binder = (android.os.IBinder) Class.forName("android.os.ServiceManager")
                    .getMethod("getService",String.class).invoke(null,service);
                if (binder==null) throw new IOException();
                android.os.ParcelFileDescriptor[] pipe=android.os.ParcelFileDescriptor.createPipe();
                try (InputStream input=new android.os.ParcelFileDescriptor.AutoCloseInputStream(pipe[0])) {
                    try (android.os.ParcelFileDescriptor write=pipe[1]) {
                        binder.dumpAsync(write.getFileDescriptor(),new String[0]);
                    }
                    parse(input,fields);
                }
                return;
            } catch (Exception | LinkageError unavailable) { fallback.add(service); }
        }
        Process p=null;
        try {
            p=new ProcessBuilder("/system/bin/dumpsys","-t","1",service).redirectErrorStream(true).start();
            parse(p.getInputStream(),fields);
        } catch(IOException ignored) { }
        finally { if(p!=null)p.destroy(); }
    }
    private static String sample() {
        Map<String,Integer> fields = new LinkedHashMap<>();
        for (String key : new String[]{"level","scale","status","temperature","Thermal Status"}) fields.put(key,null);
        dump("battery",fields);
        dump("thermalservice",fields);
        long[] sums = new long[3]; int[] counts = new int[3];
        for (int i=0;i<zones.size();i++) try {
            int value = Integer.parseInt(read(zones.get(i)));
            if (value>=1000 && value<=125000) { int g=groups.get(i); sums[g]+=value; counts[g]++; }
        } catch (Exception ignored) { }
        StringBuilder msg = new StringBuilder("DXT1");
        for (Integer value : fields.values()) msg.append('|').append(value==null ? "" : value.toString());
        for (int g=0;g<3;g++) msg.append('|').append(counts[g]==0 ? "" : Long.toString(Math.round((double)sums[g]/counts[g])));
        return msg.toString();
    }
    public static void main(String[] args) throws Exception {
        Thread reader = new Thread(() -> {
            try { while (System.in.read()!=-1) ping=System.nanoTime(); }
            catch (IOException ignored) { }
            System.exit(0);
        });
        reader.setDaemon(true); reader.start();
        Thread watchdog = new Thread(() -> {
            while (TimeUnit.NANOSECONDS.toSeconds(System.nanoTime()-ping)<12) {
                try { Thread.sleep(1000); } catch (InterruptedException e) { break; }
            }
            System.exit(0);
        });
        watchdog.setDaemon(true); watchdog.start();
        discover();
        String last = "";
        while (true) {
            long start=System.nanoTime();
            String value=sample();
            System.out.println(value.equals(last) ? "DXT1=" : value);
            if (System.out.checkError()) return;
            last=value;
            Thread.sleep(Math.max(100,2000-TimeUnit.NANOSECONDS.toMillis(System.nanoTime()-start)));
        }
    }
}
