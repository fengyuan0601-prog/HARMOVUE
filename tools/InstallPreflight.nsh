; SPDX-License-Identifier: GPL-3.0-or-later
; Copyright (C) 2026 HARMOVUE contributors

!ifndef LOCALMEDIA_INSTALL_PREFLIGHT
!define LOCALMEDIA_INSTALL_PREFLIGHT
!include "FileFunc.nsh"
Var InstallGuardMutex
Var InstallBlockedFile
Var InstallBlockedError
Var InstallCheckOnly
!include "InstallTargetSafety.nsh"

!ifndef LOCALMEDIA_TEST_INSTALLER
!include "WordFunc.nsh"
; "1.2.0-rc.1+abc" -> "1.2.0" so ${VersionCompare} sees numbers only.
Function LocalMediaVersionCore
 Exch $0
 Push $1
 Push $2
 StrCpy $1 0
 lm_core_loop:
 StrCpy $2 $0 1 $1
 StrCmp $2 "" lm_core_done
 StrCmp $2 "-" lm_core_cut
 StrCmp $2 "+" lm_core_cut
 IntOp $1 $1 + 1
 Goto lm_core_loop
 lm_core_cut:
 StrCpy $0 $0 $1
 lm_core_done:
 Pop $2
 Pop $1
 Exch $0
FunctionEnd

; A newer registered version may have saved data an older build cannot keep.
; Interactive: warn, default No. Silent: refuse (1638) unless /ALLOWDOWNGRADE.
; /PRECHECKONLY never prompts. Nothing has been written at this point.
Function LocalMediaCheckDowngrade
 StrCmp $InstallCheckOnly 1 lm_downgrade_done
 ReadRegStr $0 HKCU "${LM_UNINSTALL_KEY}" "DisplayVersion"
 StrCmp $0 "" lm_downgrade_done
 Push $0
 Call LocalMediaVersionCore
 Pop $1
 Push "${APP_VERSION}"
 Call LocalMediaVersionCore
 Pop $2
 ${VersionCompare} $1 $2 $3
 StrCmp $3 1 0 lm_downgrade_done
 ${GetParameters} $1
 ClearErrors
 ${GetOptions} $1 "/ALLOWDOWNGRADE" $2
 IfErrors 0 lm_downgrade_done
 IfSilent lm_downgrade_refuse
 MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "已安装较新的 HARMOVUE $0，当前安装程序是 ${APP_VERSION}。$\r$\n$\r$\n旧版本可能无法打开新版本保存的资料库，或在保存时丢失新版本才有的设置。建议先在新版本的设置中导出备份。$\r$\n$\r$\n仍要安装旧版本吗？" IDYES lm_downgrade_done
 lm_downgrade_refuse:
 SetErrorLevel 1638
 Quit
 lm_downgrade_done:
FunctionEnd
!endif

Function .onInit
!ifndef LOCALMEDIA_TEST_INSTALLER
 ReadRegStr $0 HKCU "Software\LocalMedia" "InstallDir"
 StrCmp $0 "" 0 lm_default_ready
 System::Call 'kernel32::GetCommandLineW() w.r0'
 ClearErrors
 ${GetOptions} $0 "/D=" $1
 IfErrors 0 lm_default_ready
 ReadRegStr $0 HKCU "Software\LocalMedia" "LastInstallDir"
 StrCmp $0 "" lm_default_ready
 IfFileExists "$0\Data\library.db" 0 lm_default_ready
 StrCpy $INSTDIR $0
 lm_default_ready:
!endif
 StrCpy $InstallCheckOnly 0
 ${GetParameters} $0
 ClearErrors
 ${GetOptions} $0 "/PRECHECKONLY" $1
 IfErrors +2
 StrCpy $InstallCheckOnly 1
 Call LocalMediaValidateRequestedTarget
!ifndef LOCALMEDIA_TEST_INSTALLER
 Call LocalMediaCheckDowngrade
!endif
 System::Call 'kernel32::CreateMutexW(p 0, i 1, w "Local\HARMOVUE.Setup") p.r0 ?e'
 Pop $1
 StrCpy $InstallGuardMutex $0
 StrCmp $0 0 lm_mutex_failed
 StrCmp $1 183 lm_mutex_busy
 Return
 lm_mutex_busy:
 IfSilent +2
 MessageBox MB_OK|MB_ICONEXCLAMATION "另一个 HARMOVUE 安装程序正在运行，请先关闭它。"
 SetErrorLevel 1618
 Quit
 lm_mutex_failed:
 IfSilent +2
 MessageBox MB_OK|MB_ICONEXCLAMATION "无法建立安装保护，安装尚未开始。请稍后重试。"
 SetErrorLevel 5
 Quit
FunctionEnd

; Only OPEN_EXISTING is used. No content is written, created or truncated.
; The generated list contains program payload files, never the user's Data.
!macro LocalMediaDefineTargetProbe PREFIX
Function ${PREFIX}LocalMediaProbeTarget
 Exch $0
 Push $1
 Push $2
 StrCmp $InstallBlockedFile "" 0 lm_probe_done
 StrCpy $LocalMediaCheckedPath $0
 Call ${PREFIX}LocalMediaCheckPath
 StrCmp $LocalMediaPathSafe 1 lm_probe_path_ready
 StrCpy $InstallBlockedFile $0
 StrCpy $InstallBlockedError 87
 Goto lm_probe_done
 lm_probe_path_ready:
 IfFileExists "$0" 0 lm_probe_done
 System::Call 'kernel32::CreateFileW(w r0, i 0x40000000, i 0, p 0, i 3, i 0x80, p 0) p.r1 ?e'
 Pop $2
 IntCmp $1 -1 lm_probe_blocked
 System::Call 'kernel32::CloseHandle(p r1)'
 Goto lm_probe_done
 lm_probe_blocked:
 StrCpy $InstallBlockedFile $0
 StrCpy $InstallBlockedError $2
 StrCmp $InstallBlockedError 0 0 lm_probe_done
 StrCpy $InstallBlockedError 32
 lm_probe_done:
 Pop $2
 Pop $1
 Pop $0
FunctionEnd
!macroend
!insertmacro LocalMediaDefineTargetProbe ""
!insertmacro LocalMediaDefineTargetProbe "un."

Function LocalMediaProbeDirectoryWrite
 StrCpy $0 $INSTDIR
 lm_find_existing:
 IfFileExists "$0\*.*" lm_write_probe
 ${GetParent} "$0" $1
 StrCmp $1 "" lm_write_failed
 StrCmp $1 $0 lm_write_failed
 StrCpy $0 $1
 Goto lm_find_existing
 lm_write_probe:
 ; Win32 creates a uniquely named empty file in the existing directory.
 System::Call 'kernel32::GetTempFileNameW(w r0, w "HMV", i 0, w .r1) i.r2 ?e'
 Pop $3
 IntCmp $2 0 lm_write_failed
 System::Call 'kernel32::DeleteFileW(w r1) i.r2 ?e'
 Pop $3
 IntCmp $2 0 lm_write_failed
 Return
 lm_write_failed:
 StrCpy $InstallBlockedFile $INSTDIR
 StrCpy $InstallBlockedError 5
FunctionEnd

Function LocalMediaCheckTargetReady
 lm_preflight_retry:
 StrCpy $InstallBlockedFile ""
 StrCpy $InstallBlockedError 0
 !include "${PREFLIGHT_INCLUDE}"
 Push "$INSTDIR\Uninstall.exe"
 Call LocalMediaProbeTarget
 StrCmp $InstallBlockedFile "" 0 lm_preflight_error
 Call LocalMediaProbeDirectoryWrite
 StrCmp $InstallBlockedFile "" lm_preflight_ready
 lm_preflight_error:
 DetailPrint "Installation stopped before copying files: $InstallBlockedFile (Windows $InstallBlockedError)"
 IfSilent lm_preflight_cancel
 MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "安装目录中的文件正在被占用，或暂时无法写入：$\r$\n$InstallBlockedFile$\r$\n$\r$\n请先退出 HARMOVUE（包括托盘），再点“重试”。若已退出，请检查目录是否可写。$\r$\n$\r$\n安装尚未开始，播放器数据不会被覆盖。" /SD IDCANCEL IDRETRY lm_preflight_retry
 lm_preflight_cancel:
 SetErrorLevel $InstallBlockedError
 Quit
 lm_preflight_ready:
 DetailPrint "Program files are ready for installation."
FunctionEnd
!endif
