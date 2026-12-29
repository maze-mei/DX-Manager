package android.view;
public final class InputWindowHandle {
    public String name;
    public int ownerPid,ownerUid,inputConfig,layoutParamsType;
    public final int displayId;
    public boolean replaceTouchableRegionWithCrop;
    public InputWindowHandle(InputApplicationHandle app,int display){displayId=display;}
}
