#Requires AutoHotkey v2.0
#SingleInstance Force
Persistent()

global ConfigFile := ResolveConfigPath()
global LogDir := EnvGet("LOCALAPPDATA") "\Snip2Drop"
global LogFile := LogDir "\snip2drop.log"
global StartupLnk := EnvGet("APPDATA") "\Microsoft\Windows\Start Menu\Programs\Startup\Snip2Drop.lnk"

global IsEnabled := (IniRead(ConfigFile, "Settings", "Enabled", "1") != "0")
global NotifyMode := NormalizeNotifyMode(IniRead(ConfigFile, "Settings", "Notifications", "StartupOnly"))
global ClipboardMode := NormalizeClipboardMode(IniRead(ConfigFile, "Settings", "ClipboardMode", "FileOnly"))
global FilterMode := NormalizeFilterMode(IniRead(ConfigFile, "Settings", "FilterMode", "Smart"))
global DiagnosticLog := (IniRead(ConfigFile, "Settings", "DiagnosticLog", "0") = "1")

global TargetFolder := ResolveScreenshotsFolder()
if !DirExist(TargetFolder)
    DirCreate(TargetFolder)

global StartTime := A_Now
global PendingQueue := Map()
global ProcessedFiles := Map()
global CancelledFiles := Map()
global LastImageClipTick := 0
global LastSelfClipTick := 0
global LastHandledTick := 0
global LastHandledFiles := []
global DirWatchHandle := 0
global QueueTimerActive := false

SetupTrayMenu()
LogMsg("Started Snip2Drop (AHK v" A_AhkVersion ") | Target=" TargetFolder " | ClipboardMode=" ClipboardMode " | FilterMode=" FilterMode)

if IsEnabled
    StartDirectoryWatch()
OnClipboardChange(OnClipChanged)
OnExit(CleanupOnExit)
SetTimer(TrimMemory, -2000)
if (NotifyMode != "Silent")
    ShowToast("Snip2Drop active in system tray", false, false)

ResolveConfigPath() {
    localIni := A_ScriptDir "\Snip2Drop.ini"
    if FileExist(localIni)
        return localIni
    try {
        testFile := A_ScriptDir "\.__s2d_write_test"
        FileAppend("", testFile)
        FileDelete(testFile)
        return localIni
    } catch {
        cfgDir := EnvGet("LOCALAPPDATA") "\Snip2Drop"
        if !DirExist(cfgDir)
            DirCreate(cfgDir)
        return cfgDir "\Snip2Drop.ini"
    }
}

NormalizeNotifyMode(val) {
    v := StrLower(Trim(val))
    if (v = "0" || v = "silent")
        return "Silent"
    if (v = "2" || v = "all")
        return "All"
    return "StartupOnly"
}

NormalizeClipboardMode(val) {
    return (StrLower(Trim(val)) = "fileandimage") ? "FileAndImage" : "FileOnly"
}

NormalizeFilterMode(val) {
    return (StrLower(Trim(val)) = "all") ? "All" : "Smart"
}

ResolveScreenshotsFolder() {
    global ConfigFile

    try {
        custom := Trim(IniRead(ConfigFile, "Settings", "ScreenshotsFolder", ""))
        if (custom != "" && DirExist(custom))
            return RTrim(custom, "\")
    }

    shellFoldersKey := "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"

    try {
        ssKnown := ExpandEnvVars(RegRead(shellFoldersKey, "{B7BEDE81-DF94-4682-A7D8-57A52620B86F}"))
        if (ssKnown != "" && DirExist(ssKnown))
            return RTrim(ssKnown, "\")
    }

    try {
        picsKnown := ExpandEnvVars(RegRead(shellFoldersKey, "My Pictures"))
        if (picsKnown != "" && DirExist(picsKnown "\Screenshots"))
            return RTrim(picsKnown, "\") "\Screenshots"
    }

    for envName in ["OneDrive", "OneDriveConsumer"] {
        od := EnvGet(envName)
        if (od != "" && DirExist(od "\Pictures\Screenshots"))
            return RTrim(od, "\") "\Pictures\Screenshots"
    }

    userProf := EnvGet("USERPROFILE")
    if (userProf != "")
        return RTrim(userProf, "\") "\Pictures\Screenshots"

    return A_ScriptDir "\Screenshots"
}

ExpandEnvVars(str) {
    if (str = "")
        return ""
    needed := DllCall("kernel32\ExpandEnvironmentStringsW", "Str", str, "Ptr", 0, "UInt", 0, "UInt")
    if (needed <= 0)
        return str
    buf := Buffer(needed * 2, 0)
    DllCall("kernel32\ExpandEnvironmentStringsW", "Str", str, "Ptr", buf, "UInt", needed, "UInt")
    return StrGet(buf, "UTF-16")
}

SetupTrayMenu() {
    A_TrayMenu.Add()
    A_TrayMenu.Add("Enabled", ToggleEnabled)
    A_TrayMenu.Add("Launch on Windows Startup", ToggleStartup)
    A_TrayMenu.Add()
    A_TrayMenu.Add("Notifications: Startup & Critical Only", (*) => SetNotifyMode("StartupOnly"))
    A_TrayMenu.Add("Notifications: Critical Only (Silent)", (*) => SetNotifyMode("Silent"))
    A_TrayMenu.Add("Notifications: Every Screenshot", (*) => SetNotifyMode("All"))
    A_TrayMenu.Add()
    A_TrayMenu.Add("Clipboard: File Only (CF_HDROP)", (*) => SetClipboardMode("FileOnly"))
    A_TrayMenu.Add("Clipboard: File + Image (Compat)", (*) => SetClipboardMode("FileAndImage"))
    A_TrayMenu.Add("Filter: Windows Screenshots Only", (*) => SetFilterMode("Smart"))
    A_TrayMenu.Add("Filter: All PNG Files", (*) => SetFilterMode("All"))
    A_TrayMenu.Add()
    A_TrayMenu.Add("Open Screenshots Folder", (*) => Run('explorer.exe "' TargetFolder '"'))
    A_TrayMenu.Add("Set Custom Screenshots Folder...", ChooseCustomFolder)
    A_TrayMenu.Add("Reset to Auto-Detected Folder", ResetCustomFolder)
    A_TrayMenu.Add()
    A_TrayMenu.Add("Diagnostic Logging", ToggleDiagnosticLog)
    A_TrayMenu.Add("Open Diagnostic Log", OpenDiagnosticLog)
    A_TrayMenu.Default := "Enabled"
    UpdateTrayState()
}

UpdateTrayState() {
    global IsEnabled, NotifyMode, ClipboardMode, FilterMode, DiagnosticLog, TargetFolder

    if IsEnabled {
        A_TrayMenu.Check("Enabled")
        A_TrayMenu.Tip := "Snip2Drop (Active)`nWatching: " TargetFolder
    } else {
        A_TrayMenu.Uncheck("Enabled")
        A_TrayMenu.Tip := "Snip2Drop (Paused)`nWatching: " TargetFolder
    }

    if IsStartupEnabled()
        A_TrayMenu.Check("Launch on Windows Startup")
    else
        A_TrayMenu.Uncheck("Launch on Windows Startup")

    A_TrayMenu.Uncheck("Notifications: Startup & Critical Only")
    A_TrayMenu.Uncheck("Notifications: Critical Only (Silent)")
    A_TrayMenu.Uncheck("Notifications: Every Screenshot")
    if (NotifyMode = "Silent")
        A_TrayMenu.Check("Notifications: Critical Only (Silent)")
    else if (NotifyMode = "All")
        A_TrayMenu.Check("Notifications: Every Screenshot")
    else
        A_TrayMenu.Check("Notifications: Startup & Critical Only")

    if (ClipboardMode = "FileOnly") {
        A_TrayMenu.Check("Clipboard: File Only (CF_HDROP)")
        A_TrayMenu.Uncheck("Clipboard: File + Image (Compat)")
    } else {
        A_TrayMenu.Uncheck("Clipboard: File Only (CF_HDROP)")
        A_TrayMenu.Check("Clipboard: File + Image (Compat)")
    }

    if (FilterMode = "Smart") {
        A_TrayMenu.Check("Filter: Windows Screenshots Only")
        A_TrayMenu.Uncheck("Filter: All PNG Files")
    } else {
        A_TrayMenu.Uncheck("Filter: Windows Screenshots Only")
        A_TrayMenu.Check("Filter: All PNG Files")
    }

    if DiagnosticLog
        A_TrayMenu.Check("Diagnostic Logging")
    else
        A_TrayMenu.Uncheck("Diagnostic Logging")
}

SetClipboardMode(mode) {
    global ClipboardMode, ConfigFile
    ClipboardMode := NormalizeClipboardMode(mode)
    IniWrite(ClipboardMode, ConfigFile, "Settings", "ClipboardMode")
    LogMsg("ClipboardMode changed to " ClipboardMode)
    UpdateTrayState()
    ShowToast("Clipboard mode: " ClipboardMode, true)
}

SetFilterMode(mode) {
    global FilterMode, ConfigFile
    FilterMode := NormalizeFilterMode(mode)
    IniWrite(FilterMode, ConfigFile, "Settings", "FilterMode")
    LogMsg("FilterMode changed to " FilterMode)
    UpdateTrayState()
    ShowToast("Filter mode: " FilterMode, true)
}

ToggleEnabled(*) {
    global IsEnabled, ConfigFile, PendingQueue, QueueTimerActive
    IsEnabled := !IsEnabled
    IniWrite(IsEnabled ? "1" : "0", ConfigFile, "Settings", "Enabled")
    if IsEnabled {
        StartDirectoryWatch()
        ShowToast("Snip2Drop enabled", true)
    } else {
        SetTimer(ProcessPendingQueue, 0)
        QueueTimerActive := false
        PendingQueue.Clear()
        StopDirectoryWatch()
        ShowToast("Snip2Drop paused", true)
    }
    LogMsg("Enabled=" (IsEnabled ? "1" : "0"))
    UpdateTrayState()
    SetTimer(TrimMemory, -500)
}

IsStartupEnabled() {
    global StartupLnk
    if FileExist(StartupLnk)
        return true
    startupScript := EnvGet("APPDATA") "\Microsoft\Windows\Start Menu\Programs\Startup\" A_ScriptName
    return (StrLower(A_ScriptFullPath) = StrLower(startupScript))
}

ToggleStartup(*) {
    global StartupLnk
    startupDir := EnvGet("APPDATA") "\Microsoft\Windows\Start Menu\Programs\Startup"
    startupScript := startupDir "\" A_ScriptName

    if FileExist(StartupLnk) {
        FileDelete(StartupLnk)
        ShowToast("Removed from Windows Startup", true)
    } else if (StrLower(A_ScriptFullPath) = StrLower(startupScript)) {
        ShowToast("Already running directly from Startup folder", true)
    } else {
        if !DirExist(startupDir)
            DirCreate(startupDir)
        FileCreateShortcut(A_AhkPath, StartupLnk, A_ScriptDir, '"' A_ScriptFullPath '"', "Snip2Drop Screenshot Helper")
        ShowToast("Added to Windows Startup", true)
    }
    UpdateTrayState()
}

SetNotifyMode(mode) {
    global NotifyMode, ConfigFile
    NotifyMode := NormalizeNotifyMode(mode)
    IniWrite(NotifyMode, ConfigFile, "Settings", "Notifications")
    LogMsg("NotifyMode changed to " NotifyMode)
    UpdateTrayState()
}

ToggleDiagnosticLog(*) {
    global DiagnosticLog, ConfigFile
    DiagnosticLog := !DiagnosticLog
    IniWrite(DiagnosticLog ? "1" : "0", ConfigFile, "Settings", "DiagnosticLog")
    if DiagnosticLog
        LogMsg("Diagnostic logging enabled")
    UpdateTrayState()
    ShowToast(DiagnosticLog ? "Diagnostic logging enabled" : "Diagnostic logging disabled", true)
}

OpenDiagnosticLog(*) {
    global LogDir, LogFile
    if !DirExist(LogDir)
        DirCreate(LogDir)
    if !FileExist(LogFile)
        FileAppend("Snip2Drop log initialized at " FormatTime(A_Now, "yyyy-MM-dd HH:mm:ss") "`n", LogFile, "UTF-8")
    Run('notepad.exe "' LogFile '"')
}

ChooseCustomFolder(*) {
    global ConfigFile, TargetFolder, IsEnabled
    selected := DirSelect("*" TargetFolder, 3, "Select your Screenshots folder")
    if (selected = "")
        return
    IniWrite(selected, ConfigFile, "Settings", "ScreenshotsFolder")
    TargetFolder := RTrim(selected, "\")
    if IsEnabled
        RestartDirectoryWatch()
    LogMsg("Custom TargetFolder=" TargetFolder)
    UpdateTrayState()
    ShowToast("Watching: " TargetFolder, true)
}

ResetCustomFolder(*) {
    global ConfigFile, TargetFolder, IsEnabled
    try IniDelete(ConfigFile, "Settings", "ScreenshotsFolder")
    TargetFolder := ResolveScreenshotsFolder()
    if !DirExist(TargetFolder)
        DirCreate(TargetFolder)
    if IsEnabled
        RestartDirectoryWatch()
    LogMsg("Reset TargetFolder=" TargetFolder)
    UpdateTrayState()
    ShowToast("Auto-detected: " TargetFolder, true)
}

StartDirectoryWatch() {
    global TargetFolder, DirWatchHandle
    if (DirWatchHandle && DirWatchHandle != -1)
        return
    DirWatchHandle := DllCall(
        "kernel32\FindFirstChangeNotificationW",
        "Str", TargetFolder,
        "Int", false,
        "UInt", 0x13, ; FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_SIZE | FILE_NOTIFY_CHANGE_LAST_WRITE
        "Ptr"
    )
    if (DirWatchHandle && DirWatchHandle != -1)
        SetTimer(PollDirectoryWatch, 300)
}

StopDirectoryWatch() {
    global DirWatchHandle
    SetTimer(PollDirectoryWatch, 0)
    if (DirWatchHandle && DirWatchHandle != -1) {
        DllCall("kernel32\FindCloseChangeNotification", "Ptr", DirWatchHandle)
        DirWatchHandle := 0
    }
}

RestartDirectoryWatch() {
    StopDirectoryWatch()
    StartDirectoryWatch()
}

OnClipChanged(DataType) {
    global IsEnabled, LastSelfClipTick, LastImageClipTick, LastHandledFiles, LastHandledTick
    global PendingQueue, QueueTimerActive

    if !IsEnabled
        return

    if (A_TickCount - LastSelfClipTick < 600)
        return

    if (DataType != 2) {
        CancelPendingQueue()
        return
    }

    if DllCall("user32\IsClipboardFormatAvailable", "UInt", 15)
        return

    hasImage := DllCall("user32\IsClipboardFormatAvailable", "UInt", 2)
        || DllCall("user32\IsClipboardFormatAvailable", "UInt", 8)
        || DllCall("user32\IsClipboardFormatAvailable", "UInt", 17)
    if !hasImage
        return

    LastImageClipTick := A_TickCount
    LogMsg("Image clipboard event detected")

    ; Handle race where directory watcher updated clipboard slightly before Snipping Tool wrote clipboard bitmap
    if (LastHandledFiles.Length > 0 && (A_TickCount - LastHandledTick < 1500)) {
        validFiles := []
        for fPath in LastHandledFiles {
            if FileExist(fPath)
                validFiles.Push(fPath)
        }
        if (validFiles.Length > 0) {
            if ApplyClipboardFiles(validFiles)
                return
        }
    }

    EnqueueNewCandidates(true)
}

PollDirectoryWatch() {
    global IsEnabled, DirWatchHandle

    if (!IsEnabled || !DirWatchHandle || DirWatchHandle = -1)
        return

    if (DllCall("kernel32\WaitForSingleObject", "Ptr", DirWatchHandle, "UInt", 0, "UInt") = 0) {
        DllCall("kernel32\FindNextChangeNotification", "Ptr", DirWatchHandle)
        EnqueueNewCandidates(false)
    }
}

EnqueueNewCandidates(fromClipboard) {
    global TargetFolder, StartTime, PendingQueue, ProcessedFiles, FilterMode, LastImageClipTick, QueueTimerActive

    nowStr := A_Now
    clipRecent := fromClipboard || (LastImageClipTick > 0 && (A_TickCount - LastImageClipTick <= 6000))

    Loop Files TargetFolder "\*.png", "F" {
        if (A_LoopFileTimeModified < StartTime)
            continue

        if (DateDiff(nowStr, A_LoopFileTimeModified, "Seconds") > 30)
            continue

        if (FilterMode = "Smart" && !clipRecent && !IsWindowsScreenshotName(A_LoopFileName))
            continue

        path := A_LoopFileFullPath
        sig := A_LoopFileTimeModified "|" A_LoopFileSize

        if (ProcessedFiles.Has(path) && ProcessedFiles[path].sig = sig)
            continue

        if (CancelledFiles.Has(path) && (A_TickCount - CancelledFiles[path] < 15000))
            continue

        if !PendingQueue.Has(path) {
            PendingQueue[path] := {
                firstTick: A_TickCount,
                lastSize: A_LoopFileSize,
                stableCount: 0,
                sig: sig,
                modTime: A_LoopFileTimeModified
            }
            LogMsg("Queued candidate: " A_LoopFileName " (size=" A_LoopFileSize ")")
        }
    }

    if (PendingQueue.Count > 0 && !QueueTimerActive) {
        QueueTimerActive := true
        SetTimer(ProcessPendingQueue, 100)
    }
}

IsWindowsScreenshotName(fileName) {
    return RegExMatch(fileName, "i)^(Screenshot[\s_\-(]|ScreenCapture|Capture[\s_\-])") != 0
}

ProcessPendingQueue() {
    global PendingQueue, ProcessedFiles, QueueTimerActive, LastHandledFiles, LastHandledTick

    if (PendingQueue.Count = 0) {
        SetTimer(ProcessPendingQueue, 0)
        QueueTimerActive := false
        PruneProcessedFiles()
        return
    }

    readyBatch := []
    toRemove := []

    for path, item in PendingQueue {
        if !FileExist(path) {
            LogMsg("Candidate disappeared: " path)
            toRemove.Push(path)
            continue
        }

        ; Allow up to 30 seconds for slow writes
        if (A_TickCount - item.firstTick > 30000) {
            LogMsg("Timed out waiting for file stability: " path)
            toRemove.Push(path)
            continue
        }

        try {
            curSize := FileGetSize(path)
            curTime := FileGetTime(path, "M")
        } catch {
            continue
        }

        curSig := curTime "|" curSize
        if (curSize > 0 && curSize = item.lastSize && CanOpenForRead(path)) {
            item.stableCount += 1
            item.sig := curSig
            if (item.stableCount >= 1) {
                readyBatch.Push({ path: path, sig: curSig, modTime: curTime })
                toRemove.Push(path)
            }
        } else {
            item.lastSize := curSize
            item.sig := curSig
            item.stableCount := 0
        }
    }

    for path in toRemove
        PendingQueue.Delete(path)

    if (readyBatch.Length > 0) {
        PruneProcessedFiles()
        fileList := []
        for entry in readyBatch {
            ProcessedFiles[entry.path] := { sig: entry.sig, seenTick: A_TickCount }
            fileList.Push(entry.path)
        }

        if ApplyClipboardFiles(fileList) {
            LastHandledFiles := fileList
            LastHandledTick := A_TickCount
        }
    }

    if (PendingQueue.Count = 0) {
        SetTimer(ProcessPendingQueue, 0)
        QueueTimerActive := false
        PruneProcessedFiles()
    }
}

CanOpenForRead(filePath) {
    try {
        f := FileOpen(filePath, "r")
        if !f
            return false
        f.Close()
        return true
    } catch {
        return false
    }
}

CancelPendingQueue() {
    global PendingQueue, CancelledFiles, QueueTimerActive, LastHandledTick, LastHandledFiles
    nowTick := A_TickCount
    for path, _ in PendingQueue
        CancelledFiles[path] := nowTick
    if (QueueTimerActive) {
        SetTimer(ProcessPendingQueue, 0)
        QueueTimerActive := false
    }
    PendingQueue.Clear()
    LastHandledTick := 0
    LastHandledFiles := []
}

PruneProcessedFiles() {
    global ProcessedFiles, CancelledFiles
    nowTick := A_TickCount
    if (ProcessedFiles.Count > 0) {
        stale := []
        for path, entry in ProcessedFiles {
            if (nowTick - entry.seenTick > 45000)
                stale.Push(path)
        }
        for path in stale
            ProcessedFiles.Delete(path)
    }
    if (CancelledFiles.Count > 0) {
        staleC := []
        for path, ts in CancelledFiles {
            if (nowTick - ts > 15000)
                staleC.Push(path)
        }
        for path in staleC
            CancelledFiles.Delete(path)
    }
}

ApplyClipboardFiles(filePaths) {
    global ClipboardMode, NotifyMode, LastSelfClipTick

    backup := CaptureClipboardBackup()
    keepImage := (ClipboardMode = "FileAndImage")
    extraHBitmap := 0

    if keepImage {
        cfPng := DllCall("user32\RegisterClipboardFormat", "Str", "PNG", "UInt")
        if (cfPng && !backup.Has(cfPng)) {
            try {
                rawPng := FileRead(filePaths[1], "RAW")
                if (rawPng.Size > 0 && rawPng.Size <= 67108864)
                    backup[cfPng] := rawPng
            }
        }
        if !backup.Has(8)
            extraHBitmap := LoadPngAsHBitmap(filePaths[1])
    }

    Loop 3 {
        if SetClipboardFiles(filePaths, keepImage ? backup : 0, keepImage ? extraHBitmap : 0) {
            LastSelfClipTick := A_TickCount
            if (NotifyMode = "All") {
                count := filePaths.Length
                msg := (count = 1) ? "Screenshot ready to paste as PNG!" : count " screenshots ready to paste as PNG!"
                ShowToast(msg, false, false)
            }
            LogMsg("Clipboard updated (" ClipboardMode ") with " filePaths.Length " file(s)")
            SetTimer(TrimMemory, -500)
            return true
        }
        Sleep(40 * A_Index)
    }

    if extraHBitmap
        DllCall("gdi32\DeleteObject", "Ptr", extraHBitmap)

    LogMsg("ERROR: Clipboard update failed after retries; attempting backup recovery")
    if backup.Count > 0
        RestoreClipboardBackup(backup)
    ShowToast("Clipboard update failed (previous clipboard restored if available).", true, true)
    return false
}

LoadPngAsHBitmap(pngPath) {
    hGdip := DllCall("kernel32\LoadLibrary", "Str", "gdiplus", "Ptr")
    if !hGdip
        return 0
    si := Buffer(24, 0)
    NumPut("UInt", 1, si, 0)
    token := 0
    hBmp := 0
    if DllCall("gdiplus\GdiplusStartup", "Ptr*", &token, "Ptr", si.Ptr, "Ptr", 0) = 0 {
        gpBmp := 0
        if DllCall("gdiplus\GdipCreateBitmapFromFile", "WStr", pngPath, "Ptr*", &gpBmp) = 0 && gpBmp {
            DllCall("gdiplus\GdipCreateHBITMAPFromBitmap", "Ptr", gpBmp, "Ptr*", &hBmp, "UInt", 0xFFFFFFFF)
            DllCall("gdiplus\GdipDisposeImage", "Ptr", gpBmp)
        }
        DllCall("gdiplus\GdiplusShutdown", "Ptr", token)
    }
    DllCall("kernel32\FreeLibrary", "Ptr", hGdip)
    return hBmp
}

CaptureClipboardBackup() {
    formats := Map()
    cfPng := DllCall("user32\RegisterClipboardFormat", "Str", "PNG", "UInt")
    watchFormats := [8] ; CF_DIB = 8
    if cfPng
        watchFormats.Push(cfPng)

    if !OpenClipboardWithRetry()
        return formats

    for fmt in watchFormats {
        if !DllCall("user32\IsClipboardFormatAvailable", "UInt", fmt)
            continue
        hData := DllCall("user32\GetClipboardData", "UInt", fmt, "Ptr")
        if !hData
            continue
        sz := DllCall("kernel32\GlobalSize", "Ptr", hData, "UPtr")
        if (sz <= 0 || sz > 67108864) ; Skip >64 MB sanity cap
            continue
        pSrc := DllCall("kernel32\GlobalLock", "Ptr", hData, "Ptr")
        if pSrc {
            buf := Buffer(sz)
            DllCall("kernel32\RtlMoveMemory", "Ptr", buf.Ptr, "Ptr", pSrc, "UPtr", sz)
            DllCall("kernel32\GlobalUnlock", "Ptr", hData)
            formats[fmt] := buf
        }
    }

    DllCall("user32\CloseClipboard")
    return formats
}

RestoreClipboardBackup(backup) {
    if (backup.Count = 0)
        return false
    if !OpenClipboardWithRetry()
        return false

    DllCall("user32\EmptyClipboard")
    for fmt, buf in backup {
        hMem := AllocGlobalFromBuffer(buf)
        if hMem {
            if !DllCall("user32\SetClipboardData", "UInt", fmt, "Ptr", hMem, "Ptr")
                DllCall("kernel32\GlobalFree", "Ptr", hMem)
        }
    }
    DllCall("user32\CloseClipboard")
    LogMsg("Restored previous clipboard backup (" backup.Count " format(s))")
    return true
}

AllocGlobalFromBuffer(buf) {
    hMem := DllCall("kernel32\GlobalAlloc", "UInt", 0x0042, "UPtr", buf.Size, "Ptr")
    if !hMem
        return 0
    pMem := DllCall("kernel32\GlobalLock", "Ptr", hMem, "Ptr")
    if !pMem {
        DllCall("kernel32\GlobalFree", "Ptr", hMem)
        return 0
    }
    DllCall("kernel32\RtlMoveMemory", "Ptr", pMem, "Ptr", buf.Ptr, "UPtr", buf.Size)
    DllCall("kernel32\GlobalUnlock", "Ptr", hMem)
    return hMem
}

OpenClipboardWithRetry() {
    Loop 15 {
        if DllCall("user32\OpenClipboard", "Ptr", A_ScriptHwnd, "Int")
            return true
        Sleep(25)
    }
    return false
}

SetClipboardFiles(filePaths, extraFormats := 0, extraHBitmap := 0) {
    if (filePaths.Length = 0)
        return false

    totalChars := 1 ; trailing double-null
    for fp in filePaths
        totalChars += StrLen(fp) + 1

    bytes := 20 + totalChars * 2
    hDrop := DllCall("kernel32\GlobalAlloc", "UInt", 0x0042, "UPtr", bytes, "Ptr")
    if !hDrop
        return false

    pDrop := DllCall("kernel32\GlobalLock", "Ptr", hDrop, "Ptr")
    if !pDrop {
        DllCall("kernel32\GlobalFree", "Ptr", hDrop)
        return false
    }

    NumPut("UInt", 20, pDrop, 0)
    NumPut("UInt", 1, pDrop, 16)
    offset := 20
    for fp in filePaths {
        StrPut(fp, pDrop + offset, "UTF-16")
        offset += (StrLen(fp) + 1) * 2
    }
    DllCall("kernel32\GlobalUnlock", "Ptr", hDrop)

    hEffect := DllCall("kernel32\GlobalAlloc", "UInt", 0x0042, "UPtr", 4, "Ptr")
    if hEffect {
        pEffect := DllCall("kernel32\GlobalLock", "Ptr", hEffect, "Ptr")
        if pEffect {
            NumPut("UInt", 1, pEffect, 0) ; DROPEFFECT_COPY
            DllCall("kernel32\GlobalUnlock", "Ptr", hEffect)
        }
    }

    if !OpenClipboardWithRetry() {
        DllCall("kernel32\GlobalFree", "Ptr", hDrop)
        if hEffect
            DllCall("kernel32\GlobalFree", "Ptr", hEffect)
        return false
    }

    DllCall("user32\EmptyClipboard")
    res := DllCall("user32\SetClipboardData", "UInt", 15, "Ptr", hDrop, "Ptr") ; CF_HDROP
    if !res {
        DllCall("kernel32\GlobalFree", "Ptr", hDrop)
        if hEffect
            DllCall("kernel32\GlobalFree", "Ptr", hEffect)
        DllCall("user32\CloseClipboard")
        return false
    }

    if hEffect {
        cfDropEffect := DllCall("user32\RegisterClipboardFormat", "Str", "Preferred DropEffect", "UInt")
        if !cfDropEffect || !DllCall("user32\SetClipboardData", "UInt", cfDropEffect, "Ptr", hEffect, "Ptr")
            DllCall("kernel32\GlobalFree", "Ptr", hEffect)
    }

    if IsObject(extraFormats) {
        for fmt, buf in extraFormats {
            hMem := AllocGlobalFromBuffer(buf)
            if hMem {
                if !DllCall("user32\SetClipboardData", "UInt", fmt, "Ptr", hMem, "Ptr")
                    DllCall("kernel32\GlobalFree", "Ptr", hMem)
            }
        }
    }

    if extraHBitmap {
        if !DllCall("user32\SetClipboardData", "UInt", 2, "Ptr", extraHBitmap, "Ptr") ; CF_BITMAP = 2
            DllCall("gdi32\DeleteObject", "Ptr", extraHBitmap)
    }

    DllCall("user32\CloseClipboard")
    return true
}

ShowToast(msg, isCritical := false, force := false) {
    global NotifyMode
    if (!isCritical && !force && NotifyMode = "Silent")
        return
    ToolTip(msg)
    SetTimer(HideToast, -2000)
}

HideToast() {
    ToolTip()
}

LogMsg(msg) {
    global DiagnosticLog, LogDir, LogFile
    if !DiagnosticLog
        return
    try {
        if !DirExist(LogDir)
            DirCreate(LogDir)
        if (FileExist(LogFile) && FileGetSize(LogFile) > 262144)
            FileMove(LogFile, LogFile ".old", true)
        FileAppend("[" FormatTime(A_Now, "yyyy-MM-dd HH:mm:ss") "] " msg "`n", LogFile, "UTF-8")
    }
}

TrimMemory() {
    hProc := DllCall("kernel32\GetCurrentProcess", "Ptr")
    DllCall("kernel32\SetProcessWorkingSetSizeEx", "Ptr", hProc, "UPtr", -1, "UPtr", -1, "UInt", 0)
}

CleanupOnExit(*) {
    StopDirectoryWatch()
}
