# Windows 工作台建置與驗證

在 Visual Studio 2022 x64 Developer PowerShell 的原始碼根目錄操作。本機使用 MSVC 19.44、Windows SDK 10.0.26100.0、CMake 3.31.6、Ninja 1.13.2 和 .NET Framework 4.8。C# 工作台會把當次核心的 SHA-256 編入程式，核心變更後須重建工作台。

```powershell
cmake -S . -B qa/build -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TRY_COMPILE_CONFIGURATION=Release
cmake --build qa/build --target putty
& ./windows/workspace/Build.ps1 -Core ./qa/build/putty.exe -Output ./stable/PuTTY-Workstation
```

1.2.0 的 PDF 預覽在建置時參考 Windows SDK 的 `UnionMetadata\10.*\Windows.winmd` 與 .NET Framework 的 Windows Runtime 組件。建置腳本選用已安裝的最新一份 Windows 10 或 11 SDK 中繼資料。執行時由 Windows 內建的 Windows.Data.Pdf 顯示內容。

## 本機回歸測試

使用 64 位元 Python 3.12。請在允許建立非互動視窗站的 Windows 測試帳號執行。測試只向 127.0.0.1 動態連接埠建立連線，透過臨時主機金鑰與測試伺服器確認指紋，使用 Connect Once，不在伺服器上執行傳來的指令。測試會建立、移除本輪專用的隨機 QA 站台，並比對前後清單。測試前請使用沒有自訂 Default Settings 的測試帳號，以免繼承代理或轉送設定。

```powershell
python -m pip install --target qa/deps paramiko==4.0.0 Pillow
cmake --build qa/build --target workstation_fixture
& ./windows/workspace/Build.ps1 -Core ./qa/build/putty.exe -Output ./qa/ui -TestBuild
& ./windows/workspace/Build.ps1 -Core ./qa/build/QA-test.exe -Output ./qa/ui-fixture -TestBuild
python test/workstation/windows/site_test.py
python test/workstation/windows/arrow_test.py
python test/workstation/windows/transfer_test.py
python test/workstation/windows/workspace_test.py
python test/workstation/windows/workspace_test.py --images
```

方向鍵測試核對一般及應用程式游標模式。另可在已安裝 tmux 的 Ubuntu 執行 `python3 test/workstation/windows/tmux_arrow_test.py`。它使用獨立的臨時 socket 與空白設定重播按鍵，不會連入現有工作階段。工作區測試另會檢查本機及遠端 TCP 轉送的建立、取消與資料收發，並用合成的 PNG 檔驗證 SFTP 圖片預覽。

選用的 Ubuntu 整合測試可在 WSLg 環境使用一般使用者執行 `python3 test/workstation/windows/wsl_session_test.py tmux x11`，也可只列出一項。需安裝 tmux、script、OpenSSH、xauth、xdpyinfo 及 libX11。測試使用隔離的 tmux 及臨時的回環 SSH 伺服器，金鑰和信任紀錄只放在家目錄下的測試暫存資料夾。圖形測試會建立並銷毀一個不顯示的 X11 視窗。

一般分頁測試使用原生正式核心及含測試入口的工作台，並另外開啟、關閉實際套件。圖片測試專用的 `QA-test.exe` 在編譯時以合成圖取代剪貼簿讀取 API，使用原本的按鍵、PNG、WIC、SSH 與 SFTP 程式碼。這個目標不會由正常建置自動產生，也不隨套件配送。測試截圖與測試用 XML 位於 `qa/run-*`。真實桌面擷取、IME、跨螢幕 DPI 和公司環境須另外實測。

工作區回歸測試使用四個短期的本機 SSH 測試站。前兩個測試站用於切換、調整分割、收合連線欄、傳檔、分頁重排及跨視窗移動。還原測試以新的兩個本機埠代入快照，確認工作區的排列和輸入路由。只有測試核心會在測試目錄產生終端擷取用的 BMP，並由測試工作台與 WPF 畫面一起輸出為 split.png。

一般回歸測試另會在該輪的測試目錄建立合成大檔。以 Windows Shell 的資料物件及資料夾拖放目標測試檔案格式，核對 SFTP 傳輸、分塊邊界、取消、斷流清理及 SHA-256。相關格式見 [Microsoft 的 Shell 檔案資料交換格式](https://learn.microsoft.com/en-us/windows/win32/shell/clipboard)。測試不需要讀寫系統剪貼簿。

0.4.0 的回歸項目也涵蓋資料夾遞迴、Windows Shell 接收空目錄、終端歷史、指令填入、重連時重新驗證主機、模擬的 tmux 與主機資源資料、圖片預覽及清理。測試核心另提供固定多行文字和擷取入口，正常的 PuTTY-Core.exe 不含這些入口。

Windows Hello 使用 [UserConsentVerifier 的桌面介面](https://learn.microsoft.com/en-us/windows/win32/api/userconsentverifierinterop/nf-userconsentverifierinterop-iuserconsentverifierinterop-requestverificationforwindowasync)，自動測試只取得介面，不要求驗證。備份使用 [ProtectedData](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata?view=netframework-4.8.1) 的 CurrentUser 範圍。

預覽回歸測試會自動跟著兩輪 workspace_test.py 執行。測試用 SFTP 站提供 5 GiB 的虛擬 log、20,000 行的分段範例、可追加與輪替的 log、UTF-8 跨區段字串、兩頁 PDF、原始碼、Markdown、CSV 和無效資料。測試程式記錄實際讀取位移，檢查 Windows 預覽控制項、翻頁像素與關閉後的連線狀態。測試資料和擷取的畫面僅在本機 QA 目錄產生。

兩輪 workspace_test.py 均包含 AI 工作台。Windows 以兩條回環 SSH 連線模擬直接啟動、同編號的 tmux 窗格、Claude Code 確認提示與 Codex 輸出。檢查狀態、篩選、預覽路徑、通知訂閱、失效目標與還原指令。wsl_session_test.py tmux 另在獨立 tmux 驗證非作用中窗格擷取、跨視窗選取及原 shell 保留。測試無需 AI 服務帳號，不能取代各版本 CLI 的實測。

1.6.0 新增 Windows 原生快捷鍵、歷史、報告、轉送組合、編輯、輸入診斷及專案還原檢查。Ubuntu 執行 `python3 -B test/workstation/windows/studio_test.py` 驗證隔離的 Git、tmux、檔案讀寫、衝突及模擬的 AI 工作紀錄。歷史和報告只使用合成內容。執行 `launch_test.py` 也會測試兩種 Resume 命令。

1.5.0 的工作台測試涵蓋綁定和過期目標、兩種啟動要求、摘要、通知及勿擾、健康檢查、原生 Ctrl + 左鍵網址、拖入後的 SFTP 傳輸與填入路徑，以及跨段定位行號。回環伺服器只回覆預設的測試資料。

既有的工作台測試另涵蓋原生 Ctrl + Shift + Space、兩個主機的官方狀態範例、待處理工作和 Git Diff。回環站台比對收到的固定查詢與 ssh/ws-agents.py、ssh/ws-diff.py、ssh/ws-health.sh、ssh/ws-studio.py，不執行來自網路的程式。CMake 在建置時將四份腳本編入 SSH 核心。

在 Ubuntu 執行 `python3 test/workstation/windows/status_test.py`。它會在臨時目錄建立 Git 儲存庫、模擬 Codex App Server 通訊和 Claude CLI，包含二進位檔案、多語言路徑、外部過濾器、超大變更、分段傳輸、未安裝 CLI 及不相容的回覆。不需要登入或呼叫模型。

另在 Ubuntu 執行 `python3 -B test/workstation/windows/launch_test.py`。測試使用臨時 HOME 和獨立的 TMUX_TMPDIR，透過真正的 tmux 及測試用 CLI 核對引數、專案路徑、窗格和摘要，結束時關閉自己的 tmux 伺服器。

## 發行 Windows 版本

每次交付新版都在本機建置、測試，並將 Windows 套件發布到 [公開 GitHub Releases](https://github.com/koviankevin/PuTTY-Workstation/releases)。執行下列步驟前，請使用有此專案寫入權限的 GitHub CLI 登入帳號。可用 `--gh` 指定 gh.exe 路徑。

1. 更新 `version.h`、工作台組件版本、README 下載連結、CHANGELOG.md 與 WINDOWS-QA.md。版本紀錄使用 `## vX.Y.Z-preview` 或 `## vX.Y.Z` 標題。完成上方建置與回歸測試後提交，推送 main 與對應標籤。
2. 指定剛建立的版本標籤和 ZIP 路徑。用 `--pack-from` 指向已測試的兩個執行檔所在目錄。腳本只收錄指定的兩個 x64 執行檔、標籤中的授權、使用說明、測試報告、版本紀錄、快速入門和截圖，並計算包內每個檔案的校驗值。若已打包，省略 `--pack-from` 即可單獨檢查既有 ZIP。
3. 從 1.8 起用 PowerShell 7 執行 `windows/Sign-Release.ps1 -Package $zip -Sign`，指定與程式內公開金鑰相符的當前使用者 CNG 簽章金鑰。金鑰保留在 Windows 帳戶。若遺失則既有安裝無法驗證新金鑰，須手動發布換鑰版本。不要把私鑰放到專案或 Release。可省略 -Sign 只檢查簽章。Python 發行工具使用 cryptography 再依標籤原始碼的公鑰核對。參考 [RSACng](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.rsacng.-ctor)。
4. 確定本機檢查通過後使用 `--publish`。腳本會核對指定的公開儲存庫與可見度和遠端提交，建立 Release，附上 Windows ZIP、SHA256SUMS.txt 與分離式簽章，並逐一下載核對。預覽標籤會建立 Pre-release。現有版本可用 `--verify` 單獨驗證，不覆寫附件。

```powershell
$tag = 'v1.8.0'
$zip = "./stable/PuTTY-Workstation-$($tag.Substring(1))-win64.zip"
python windows/publish_release.py $tag $zip --pack-from ./stable/PuTTY-Workstation
& ./windows/Sign-Release.ps1 -Package $zip -Sign
python windows/publish_release.py $tag $zip --publish
```

發布後確認輸出包含 `VERIFIED`，交付 Release 和 Windows ZIP 連結。校驗檔用於核對下載內容，發行人簽章另依下節處理。

## 選用的更新包簽署

供發行人操作。請以自己的受信任程式碼簽章憑證簽署完成打包的 ZIP。ZIP 內需有 `PuTTY-Workstation/` 子目錄，包含兩個執行檔及 LICENCE。切勿分發簽章私鑰。本版沒有隨附憑證，也沒有線上更新來源。

```powershell
& ./test/workstation/windows/Sign-Update.ps1 -Package ./PuTTY-Workstation-update.zip -Thumbprint $certificate.Thumbprint
```

腳本在目前使用者的個人憑證存放區尋找指定的現有憑證，產生同名 `.zip.p7s` 分離式 CMS 簽章並列印發行憑證 SHA-256。使用者須透過獨立可信管道核對該 SHA-256，再填入「工作台設定 → 更新驗證」。程式以 [SignedCms.CheckSignature](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.pkcs.signedcms.checksignature?view=netframework-4.8.1) 與憑證鏈檢查驗證，僅解壓較新版的兩個執行檔與授權，保留原版本，不自動執行。此簽章針對 ZIP，與 exe 的 Authenticode 簽章分開。

## 1.8.0 跳板、指令與發行測試

在 Windows 測試環境跑上述工作台、站台、鍵盤、SFTP、剪貼簿與穩定性項目，並增加以下項目。跳板測試的每一跳只可連到固定的下一台回環測試站。hooks_test.py 使用隔離的互動式 Shell，缺少 Zsh 會顯示 SKIP。請確認兩個 Shell 的結果。保留 $zip 參數供打包後額外驗證。--online 只在要求查詢公開來源時使用，當線上版本相同時下載並核對更新包，拒絕覆蓋目前版本。

```powershell
python test/workstation/windows/jump18.py
wsl.exe -d Ubuntu -- python3 -B test/workstation/windows/hooks_test.py
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /out:qa\distribution-checks.exe test\workstation\DistributionChecks.cs
$exe = './stable/PuTTY-Workstation/PuTTY-Workstation.exe'
& ./qa/distribution-checks.exe $exe
& ./qa/distribution-checks.exe $exe $zip
& ./qa/distribution-checks.exe $exe --online
```

## 1.7.0 續傳、穩定性與剪貼簿

兩輪工作台測試涵蓋分段續傳、跨兩條獨立 SSH 連線的 SFTP 中繼、暫停、SHA-256、快捷鍵篩選與交接。Ubuntu 的 studio_test.py 另測真實 Git 檔案與區塊復原、暫存區及衝突保護、搜尋、程序資訊、校驗和同目錄發布。

```powershell
python test/workstation/windows/soak_test.py
python test/workstation/windows/real_clipboard.py --private-clipboard
```

第一項約六分鐘，使用隔離桌面和臨時回環 SSH。每回合切換方向鍵模式，連續輸出文字並驗證按鍵，主動斷線四次，包含一次短暫關閉測試監聽埠。測試只檢查收到的啟動指令，不執行模型。第二項使用獨立的非互動視窗站及其真實 Windows 剪貼簿。驗證正式核心的 PNG 與 DIB 貼圖、遠端像素、輸入路徑與還原。查看 qa/private17-result.txt 的兩次還原與 DONE。Windows 若拒絕該視窗站使用剪貼簿，請記錄為未完成，不自動切換到使用者剪貼簿。

## 選用的互動桌面剪貼簿驗證

此項測試會暫時改動正在登入的 Windows 帳戶的剪貼簿，請先確定沒有需要保留的敏感資料，使用空白或簡單純文字剪貼簿。請在互動桌面自行執行下列指令，期間不要複製、切換使用者或關閉測試程序。

```powershell
python test/workstation/windows/real_clipboard.py --real-clipboard
```

測試程式在獨立桌面啟動 `qa/build/putty.exe`，以本機、單次信任的測試 SSH 連線檢查 Windows PNG 與點陣圖兩種來源。只在記憶體保留能辨識的格式。遇到不支援的格式會在覆寫前停止，遇到外部變更會保留新內容。結果在 `qa/clipboard-result.txt`，需要兩次還原核對和兩次像素比對皆通過且末行為 DONE。此測試以程式送出 Ctrl+V 鍵盤事件，不包含操作剪取工具。
