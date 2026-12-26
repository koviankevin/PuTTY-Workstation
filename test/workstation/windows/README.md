# Windows 工作台建置與驗證

在 Visual Studio 2022 x64 Developer PowerShell 的原始碼根目錄操作。本機使用 MSVC 19.44、Windows SDK 10.0.26100.0、CMake 3.31.6、Ninja 1.13.2 和 .NET Framework 4.8。C# 工作台會把當次核心的 SHA-256 編入程式，核心變更後須重建工作台。

```powershell
cmake -S . -B qa/build -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TRY_COMPILE_CONFIGURATION=Release
cmake --build qa/build --target putty
& ./windows/workspace/Build.ps1 -Core ./qa/build/putty.exe -Output ./preview/PuTTY-Workstation
```

## 本機回歸測試

使用 64 位元 Python 3.12。請在允許建立非互動視窗站的 Windows 測試帳號執行。測試只向 127.0.0.1 動態連接埠建立連線，透過臨時主機金鑰與測試伺服器確認指紋，使用 Connect Once，不在伺服器上執行傳來的指令。測試會建立、移除本輪專用的隨機 QA 站台，並比對前後清單。測試前請使用沒有自訂 Default Settings 的測試帳號，以免繼承代理或轉送設定。

```powershell
python -m pip install --target qa/deps paramiko==4.0.0 Pillow
cmake --build qa/build --target workstation_fixture
& ./windows/workspace/Build.ps1 -Core ./qa/build/putty.exe -Output ./qa/ui -TestBuild
& ./windows/workspace/Build.ps1 -Core ./qa/build/QA-test.exe -Output ./qa/ui-fixture -TestBuild
python test/workstation/windows/site_test.py
python test/workstation/windows/transfer_test.py
python test/workstation/windows/workspace_test.py
python test/workstation/windows/workspace_test.py --images
```

一般分頁測試使用原生正式核心及含測試入口的工作台，並另外開啟、關閉實際套件。圖片測試專用的 `QA-test.exe` 在編譯時以合成圖取代剪貼簿讀取 API，使用原本的按鍵、PNG、WIC、SSH 與 SFTP 程式碼。這個目標不會由正常建置自動產生，也不隨套件配送。測試截圖與測試用 XML 位於 `qa/run-*`。真實桌面擷取、IME、跨螢幕 DPI 和公司環境須另外實測。
