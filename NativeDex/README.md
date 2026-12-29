# Native DeX helper

The Windows preview helper starts Samsung DeX on the phone and identifies its
display for scrcpy. The application controls its own session through a
token-authenticated local connection. Helper build 19 uses native wire
protocol 7 and phone loopback port 37125.

The Windows app can run Native DeX without the Companion app. The shared
Companion 3.0.0 release adds managed phone-side state, audio and power
integration. It uses a separate guardian protocol for app switch detection.
The native display has a reconnect grace of about 30 seconds after the
connection is lost. Explicit stop uses the owned session's cleanup path.

## Experimental Native 120 FPS

The helper advertises FEATURES refresh120-v1 before the existing READY frame.
The authenticated current owner requests60/120 with a versioned REFRESH command.
Wire protocol7 and Companion compatibility remain unchanged. Older helpers are
usable at60; a missing refresh capability cannot silently claim Native120.

The helper records the pre-DeX, post-activation, pre-override and applied phone
policies. On disconnect or last 120 FPS window exit it restores the pre-override
policy. At session end it restores the pre-DeX policy only if the pre-override
state matched the post-activation baseline and the current state still matches
the expected value. The independent guardian can finish pending recovery.

Keep the phone panel on. The S26 Ultra prototype measured about90 FPS with its
panel off and120 after turning it on. The preview shares the existing screen-on
policy across DeX and single windows.

## Source and license

Seven Java files adapt the activation and context code from
[ScrcpyDeX v1.1](https://github.com/Aureliano021/ScrcpyDex/tree/eebbba903b73d54bbd13210096ea28fe31e51200)
by Aureliano Peixoto and ScrcpyDeX contributors. The original
[Apache License 2.0](vendor/LICENSE) accompanies the source.
[upstream.json](upstream.json) identifies the exact files, hashes and changes.

The package includes [the license](../DexManager/licenses/ScrcpyDex-APACHE-2.0.txt)
and [the modification notice](../DexManager/licenses/ScrcpyDex-NOTICE.txt).
The same texts are in the helper JAR under META-INF. The scrcpy streaming
client has its own license.

## Build

The Windows project includes the pinned helper JAR. To rebuild it, use JDK
17, Android SDK platform 36 and build-tools 36.0.0 with
[scripts/Build-NativeDexHelper.ps1](../scripts/Build-NativeDexHelper.ps1).
The script updates the helper SHA-256 used by the Windows app and
[build-info.json](build-info.json).

네이티브 DeX 화면 생성은 ScrcpyDeX v1.1의 Java 코드 일부를 수정해 사용합니다.
원본 라이선스와 수정 고지는 배포본의 licenses 폴더와 보조 프로그램 JAR에 있습니다.

### Phone-wide screen curtain — helper 19 / Windows 3.5.0 preview

The optional final launch argument after the initial metrics flag requests a one-time Samsung Internet stop before fresh activation. Only the process holding the Native owner lock after the idle check handles it. The PC omits the request on resume, for an existing Samsung Internet single window, and when scrcpy already has a force-stop request for Samsung Internet.

The same JAR includes `PhoneDisplayServer`. Curtain protocol 3 on localhost:37126 authenticates the PC and observes the current Native control epoch through a read-only loopback socket. The observer cannot renew the Native lease. Losing either connection releases the display-0 black surface and touch sink. The Native display retains its own 30-second grace.

PC heartbeats arrive every 500 ms. The curtain controller timeout is 4 seconds and the Native heartbeat timeout is 5 seconds. A separate watchdog terminates only its own stalled curtain process. Passive cleanup relies on surface release and never forces panel power from a marker file. The acknowledgement reports input registration submission. Physical touch blocking and lock behavior require device testing.
