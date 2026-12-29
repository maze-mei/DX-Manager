package android.hardware.display;
public final class DisplayManagerGlobal {
    private static final DisplayManagerGlobal INSTANCE=new DisplayManagerGlobal();
    public static final Info DISPLAY=new Info();
    public static DisplayManagerGlobal getInstance(){return INSTANCE;}
    public Info getDisplayInfo(int display){if(display!=0)throw new AssertionError("Another display was touched");return DISPLAY;}
    public static final class Info { public int logicalWidth=1440,logicalHeight=3120,layerStack=0; }
}
