# Windows 工作台建置與驗證

在 Visual Studio 2022 x64 Developer PowerShell 的原始碼根目錄操作。本機使用 MSVC 19.44、Windows SDK 10.0.26100.0、CMake 3.31.6、Ninja 1.13.2 和 .NET Framework 4.8。請安裝 PowerShell 7、MSVC C++/CLI 支援、.NET Framework 4.8 SDK 與目標套件。MSVC 把原生終端與 C++/CLI 入口連結成一個 EXE。WPF 組件是建置中間檔，會嵌入同一個 EXE，執行時直接從記憶體載入。

```powershell
cmake -S . -B qa/build -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TRY_COMPILE_CONFIGURATION=Release
cmake --build qa/build --target workstation
$exe = './qa/build/release/PuTTY-Workstation.exe'
```

1.2.0 的 PDF 預覽在建置時參考 Windows SDK 的 `UnionMetadata\10.*\Windows.winmd` 與 .NET Framework 的 Windows Runtime 組件。建置腳本選用已安裝的最新一份 Windows 10 或 11 SDK 中繼資料。執行時由 Windows 內建的 Windows.Data.Pdf 顯示內容。

建置時 Netron.ps1 從 PyPI 下載 Netron 9.4.2 的官方 wheel，先核對固定 SHA-256，再選出 TFLite 所需的前端與 MIT 授權並包進工作台。離線建置可事先將 `netron-9.4.2-py3-none-any.whl` 放入 CMake 建置目錄。此版本移除網路更新檢查、遙測及線上服務啟動流程。更新套件時請重查來源雜湊、資源清單與瀏覽器測試。

## 本機回歸測試

1.23.0 使用 Workbench23Checks 驗證模糊排序、釘選、按鍵交換、可編輯項目、瀏覽歷史、目錄邊界、編譯資料保存及通知分組。PaneChecks 會實際切換遠端目錄，故意查詢不存在的目錄後再前進。另以兩個臨時 SSH 站台在隔離桌面核對專案規則的帳號與站台範圍、產物雜湊、通知重開後不保留工作回呼。多個模擬操作共用一條 SFTP 通道時，先等待前一次操作完成再送出下一次請求。

1.22.0 使用 Workbench22Checks 驗證同名檔案穩定判斷、舊規則、增量記錄、目錄結構、TFLite 解析、分段讀取日誌與標色。用 studio_test.py 測相同長度覆寫，pane_linux.py 測窗格摘要與範圍。在本機 OpenSSH 及 Windows 介面另測兩份模型、超過 500 筆診斷、錯誤跳轉及增量收集。中斷測試連線，在遠端改寫同名同大小產物並附加日誌，核對原分頁自動重連後的兩種補查通知、未變更檔案跳過及舊版本保留。

1.21.0 使用 Workbench21Checks 驗證窗格識別、通知門檻、診斷比較、32,000 行突發日誌、UTF-8 邊界、前後文核對、產物穩定判斷、規則保存及同名編號。pane_linux.py 在相同 tmux 伺服器的不同登入驗證範圍和跳轉。使用隔離的 OpenSSH 站台確認背景佇列寫入時仍可操作介面，並核對新檔通知及下載。

1.20.0 另以 Workbench20Checks 測試路徑對應保存與前綴界線、編譯器訊息、tmux 歷史解析、合併日誌、排除規則與跨批次復原。Linux 的 pane_linux.py 在獨立測試伺服器讓文字捲出畫面，驗證只從該登入的作用中窗格取回。另用兩台臨時 OpenSSH 測合併追蹤、關閉再開啟、通知規則和工作區。大型佇列測試應區分排入項目數與實際傳輸檔案數。

1.19.0 除原有回歸外，在隔離視窗站用合成 CF_HDROP，分別在 tmux 左右窗格按 Ctrl + V。核對目的地、檔案摘要、模式、填入的引號和剪貼簿還原。測試拖曳短暫經過分頁、移出後重新計時、停留切換與收合狀態。不要使用個人資料或剪貼簿。

使用兩個獨立回環 SSH 站台，測試從終端取得遠端剪貼簿、跨分頁貼上、同名改名、同站台複製、檔案和空資料夾混合往返。跨主機同步測試只勾選差異，檢查反向、子目錄依賴和兩端摘要。Linux 的 studio_test.py 另外測試分段複製、錯誤位置、同名更新中斷、同時修改與模式保留。

寫回前的舊內容應只出現在正確站台的編輯歷史中。檢查日誌的 CRLF、中文、跨兩輪的關鍵字、重複輪詢、重連與輪替。通知不要包含原文，從通知開啟時應核對原始片段再定位。

1.18.0 的回歸包含工作區快照、待傳目錄依賴、草稿歸屬、搜尋與預覽分頁。另以兩台獨立的測試 SSH 服務驗證下列情境。每次都用臨時資料目錄並核對主機指紋。

1. 保持一個工作台開啟，強制結束另一個測試工作台，確認對應子程序退出。重新啟動，核對只有已退出的工作區供選取，還原、正常關閉再啟動應無異常提示。
2. 在兩站準備相同 CSV，先比對相同，再變更一端一行。核對文字與目錄比較、遠端搜尋行號，確認沒有寫入另一端。
3. 對混有 INFO 與 ERROR 的日誌開啟追蹤與錯誤篩選，中斷 TCP 再登入原站，替換成較短且含 FATAL 的檔案，核對新內容、輪替提示和篩選狀態。

1.17 的 WorkspaceChecks 會在第四條合成連線中斷後暫停重連、發送喚醒事件、等過第一次間隔，再要求立即重試。測試伺服器需留出至少 12 秒等待重新驗證主機。另檢查加密位置、舊工作區、跨電腦備份、變更目的地和先驗證再開啟專案。Linux 的 pane_linux.py 會在兩條獨立的 tmux 連線、一般 Shell 和同一連線有多個候選用戶端時核對位置。

另以拋棄式 OpenSSH 帳號、預設 tmux socket 和合成目錄測試正式版。存入中文目錄後中斷 TCP，確認相同分頁重新登入並回到目錄。再將位置改為現存的 tmux Session，第二次中斷後應能接回。請同時檢查只有名稱前綴、目錄消失、正常登出、長時間網路不可用及中斷時不重播輸入。

使用 64 位元 Python 3.12。請在允許建立非互動視窗站的 Windows 測試帳號執行。測試只向 127.0.0.1 動態連接埠建立連線，透過臨時主機金鑰與測試伺服器確認指紋，使用 Connect Once，不在伺服器上執行傳來的指令。測試會建立、移除本輪專用的隨機 QA 站台，並比對前後清單。測試前請使用沒有自訂 Default Settings 的測試帳號，以免繼承代理或轉送設定。

```powershell
python -m pip install --target qa/deps paramiko==4.0.0 Pillow
cmake --build qa/build --target workstation_test workstation_test_images
python test/workstation/windows/menu_test.py
python test/workstation/windows/caption_test.py
python test/workstation/windows/ime_test.py
python test/workstation/windows/notification_test.py
python test/workstation/windows/settings_check.py
python test/workstation/windows/site_test.py
python test/workstation/windows/profile_test.py
python test/workstation/windows/arrow_test.py
python test/workstation/windows/isolation_test.py
python test/workstation/windows/phase_test.py
python test/workstation/windows/highlight_test.py
python test/workstation/windows/transfer_test.py
python test/workstation/windows/workspace_test.py
python test/workstation/windows/workspace_test.py --images
```

profile_test.py 使用兩個隨機名稱的臨時 PuTTY 站台，結束時移除。先確認工作台建立站台不覆寫同名設定，再從完整設定儲存並連線。變更鍵盤、代理和遠端轉送後，從相同 SSH 站台複製、重連、還原及讀取 SFTP，核對中斷重連與刪除設定的行為。Netron 測試以獨立設定目錄的無介面 Microsoft Edge 開啟合成 TFLite，核對 ReLU 圖形及一次性讀取。需安裝 Edge。

notification_test.py 以正式 EXE 連線，在隔離桌面核對標題列保留工作台選單、沒有通知中心直達項目。預設站台收到響鈴不增加未讀，連續兩次以 Ctrl + Shift + J 開啟再關閉通知中心，SSH 不應收到按鍵資料。

ime_test.py 在同樣的隔離桌面連線，從 SSH 要求終端機回報游標行列，並以 GetGUIThreadInfo 核對鍵盤焦點、系統游標所屬視窗和座標。模擬開始組字、開啟候選清單和結束組字，檢查重畫、字體縮放和切換焦點，再用 WM_CHAR 傳送中文。實際選字視窗仍須在互動桌面以輸入法測試。

caption_test.py 以正式 EXE 還原本機測試 SSH 連線。測試從外層視窗頂端量到 PuTTY 子視窗的用戶區，核對子視窗樣式和邊界，並在最大化、還原及切換管理介面後重測。只截取 WPF 內容會漏掉原生視窗的標題。測試最後送出 Shift + 左方向鍵，確認 SSH 仍能傳送按鍵。

menu_test.py 會在隔離桌面讀取正式 EXE 內嵌的 WPF 介面。比較預設、Aero 和 Aero2 的選單及子選單，檢查左側是否有連續亮色欄，並量測標題與分頁總高度，驗證最大化、還原和關閉。工作台測試另外透過實際的「完整 PuTTY 設定」連入回環 SSH，確認同一個程序被工作台接納及 SFTP 起始目錄。普通相對檔名測試使用合成的二進位檔頭。

`settings_check.py` 在一般顯示模式巡覽設定頁面，檢查欄位邊界、搜尋、鍵盤與滑鼠設定、取消和 GDI / USER 物件數。使用 `python test/workstation/windows/settings_check.py home search 3 7` 另存內建示範站台的設定畫面到 `qa/prefs-*.bmp`。Windows 高對比模式沿用原生設定視窗。

方向鍵測試核對一般及應用程式游標模式下的按鍵編碼。isolation_test.py 只複製正式 EXE 到含空白和中文的臨時目錄，建立兩條本機 SSH，結束其中一個測試程序，確認另一個程序能原地繼續收發資料。

選用的 Ubuntu 圖形測試可在 WSLg 使用一般使用者執行 `python3 test/workstation/windows/wsl_session_test.py x11`。使用暫存的回環 SSH 伺服器，金鑰和信任紀錄只放在測試目錄。

phase_test.py 使用回環埠、暫時接受連線後關閉的通訊端和本機 SSH 站，核對 TCP、握手與登入完成。highlight_test.py 僅擷取測試終端的用戶區，逐行比較開關高亮、既有 ANSI 色彩和替代畫面。兩輪工作台測試會額外接受兩次同站新登入，驗證重開與複製後都沒有重播命令。

一般分頁測試從 `qa/build/ui` 取單一測試用 EXE，確認各連線使用同一檔案且程序 ID 不同，並另外開啟、關閉正式版。圖片測試專用的 `qa/build/ui-fixture/PuTTY-Workstation.exe` 在編譯時以合成圖取代剪貼簿讀取 API，使用原本的按鍵、PNG、WIC、SSH 與 SFTP 程式碼。這個目標不會由正常建置自動產生，也不隨套件配送。測試截圖與測試用 XML 位於 `qa/run-*`。真實桌面擷取、IME、跨螢幕 DPI 和公司環境須另外實測。

工作區回歸測試使用四個短期的本機 SSH 測試站。前兩個測試站用於切換、調整分割、收合連線欄、傳檔、分頁重排及跨視窗移動。還原測試以新的兩個本機埠代入快照，確認工作區的排列和輸入路由。只有測試核心會在測試目錄產生終端擷取用的 BMP，並由測試工作台與 WPF 畫面一起輸出為 split.png。

一般回歸測試另會在該輪的測試目錄建立合成大檔。以 Windows Shell 的資料物件及資料夾拖放目標測試檔案格式，核對 SFTP 傳輸、分塊邊界、取消、斷流清理及 SHA-256。相關格式見 [Microsoft 的 Shell 檔案資料交換格式](https://learn.microsoft.com/en-us/windows/win32/shell/clipboard)。測試不需要讀寫系統剪貼簿。

還原預設站台工作區時，驗證每個分頁均開啟 Shell，沒有啟動舊動作或遠端監看。這些站台未開啟位置記憶。測試核心提供合成資料及擷取入口，正式核心不含這些入口。

Windows Hello 使用 [UserConsentVerifier 的桌面介面](https://learn.microsoft.com/en-us/windows/win32/api/userconsentverifierinterop/nf-userconsentverifierinterop-iuserconsentverifierinterop-requestverificationforwindowasync)，自動測試只取得介面，不要求驗證。備份使用 [ProtectedData](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata?view=netframework-4.8.1) 的 CurrentUser 範圍。

預覽回歸測試會自動跟著兩輪 workspace_test.py 執行。測試用 SFTP 站提供 5 GiB 的虛擬 log、20,000 行的分段範例、可追加與輪替的 log、UTF-8 跨區段字串、兩頁 PDF、原始碼、Markdown、CSV 和無效資料。測試程式記錄實際讀取位移，檢查 Windows 預覽控制項、翻頁像素與關閉後的連線狀態。測試資料和擷取的畫面僅在本機 QA 目錄產生。

PreviewChecks 的 ScrollChecks 以 WPF 滾輪事件和捲軸測試中文 CRLF 紀錄。延遲一次 SFTP 回應，在回傳前捲到頂部，確認過期內容不會蓋掉閱讀位置。暫停期間跨過一次定時更新，回到底部後檢查新增的 800 行，再向上補讀並逐行核對。另測原文模式、手動停止、替換檔案、往返超過六個快取區段，以及 HTML 原始碼預覽。

FullSearchChecks 從 log 末 500 行按 Ctrl + F，使用 Shift + F3 跳到超過 9 MiB 的最後一筆。另以 48,000 行中文 CRLF 檔測試多筆命中、原文選取、跨段定位和循環跳轉。以延遲 SFTP 回應驗證 Esc 取消與輸入新搜尋詞，並檢查跨 UTF-8 邊界、超長行、相同大小的檔案替換和無效編碼。

測試站驗證固定命令內容，模擬 grep 索引、零命中、拒絕 SSH exec、不支援的命令和不完整索引。9 MiB 案例包含預覽和兩次跳轉，SFTP 讀取量應低於 1 MiB，查無結果不應額外讀取。PickChecks 依實際終端寬度輸出跨三行網址，逐行送出 Ctrl + 左鍵並核對完整字串，確認不含下一行，也不開啟瀏覽器。

兩輪工作台測試會驗證登入、重連、快捷鍵、檔案預覽及 SFTP。測試主機比對固定查詢和 ssh/ws-pane.py、ssh/ws-studio.py 的內容，使用合成回應。另核對 Ctrl + Shift + G 原樣送至遠端及登入後不會背景追蹤窗格。測試站回傳終端響鈴及 31 秒的 Shell 完成標記，驗證兩種通知的來源。工作台選單和工具列的「工具」都會列出通知中心，Ctrl + Shift + J 仍在本機開啟通知中心。

PickChecks 另用垂直分隔線和兩個不同網址模擬左右窗格，檢查每一行的原生點擊資料、只送數字座標、拒絕已變動的網址、相鄰窗格及空白回應。pane_linux.py 會在同一個 tmux 視窗放入兩條長網址，檢查 `capture-pane -J`、未取得焦點的窗格、上方狀態列、尺寸變動、複製模式和不同連線的隔離。

檔案預覽測試逐行點擊含行號和欄號的三行路徑，核對數字座標、整行摘要、工作目錄和目標檔案。另測文字變動、無回應和帶引號的中文檔名。pane_linux.py 在不同目錄放置同名檔案，透過真實 SSH 與 tmux 確認被點擊窗格的目錄。手動複測時，可在左右、上下分割中各開不同目錄，保留另一邊的焦點，分別用 Ctrl + 左鍵與 Ctrl + Shift + 左鍵點各段，核對預覽內容。

PaneChecks.cs 驗證手動選擇 SFTP 路徑、舊站台設定、4,500 筆清單捲動、拖曳傳輸和單次預覽。profile_test.py 只在新建的隨機測試站台驗證取消和確認刪除。

終端拖放測試核對 HDROP 轉換後的列欄、非作用中窗格優先於固定 SFTP 位置、無法辨識時留空、傳輸後切換焦點與同名目錄。pane_linux.py 另會核對左右、上下和放大的窗格邊角、分隔線、上下狀態列與複製模式。圖片測試用合成 PNG 核對作用中窗格的中文空格目錄、引號、像素和自訂目錄清理。手動複測可把焦點留在左側，將檔案拖到右側，接著按 Ctrl + V，核對檔案在右側、圖片在左側，左側只收到圖片路徑。

在已安裝 OpenSSH Server 和 tmux 的 Linux 上，用非 root 使用者執行 `python3 -B test/workstation/windows/pane_linux.py`。此測試使用暫時金鑰、回環位址及獨立的 TMUX_TMPDIR。檢查兩條真實 SSH 各自的窗格、目錄變更、從 Bash 進入和離開 tmux、停用工作控制時共用前景程序群組，以及同一連線有兩個用戶端的歧義，並只結束測試用 socket。

在 Ubuntu 執行 `python3 -B test/workstation/windows/studio_test.py`，以臨時檔案測試編輯、程序檢視、傳輸和實際的 grep，包含特殊字元、中文、同一行多次命中與區段雜湊。


## 發行 Windows 版本

每次交付新版都在本機建置、測試，並將 Windows 套件發布到 [公開 GitHub Releases](https://github.com/koviankevin/PuTTY-Workstation/releases)。執行下列步驟前，請使用有此專案寫入權限的 GitHub CLI 登入帳號。可用 `--gh` 指定 gh.exe 路徑。

1. 更新 `version.h`、`Desktop.cpp` 和 `Workspace.cs` 的組件版本、README 下載連結、CHANGELOG.md 與 WINDOWS-QA.md。版本紀錄使用 `## vX.Y.Z-preview` 或 `## vX.Y.Z` 標題。完成上方建置與回歸測試後提交，推送 main 與對應標籤。
2. 指定剛建立的版本標籤和 ZIP 路徑。用 `--pack-from` 指向已測試的單檔版所在目錄。腳本只收錄指定的單一 x64 執行檔、標籤中的授權、使用說明、測試報告、版本紀錄、快速入門和截圖，並計算包內每個檔案的校驗值。若已打包，省略 `--pack-from` 即可單獨檢查既有 ZIP。
3. 從 1.8 起用 PowerShell 7 執行 `windows/Sign-Release.ps1 -Package $zip -Sign`，指定與程式內公開金鑰相符的當前使用者 CNG 簽章金鑰。金鑰保留在 Windows 帳戶。若遺失則既有安裝無法驗證新金鑰，須手動發布換鑰版本。不要把私鑰放到專案或 Release。可省略 -Sign 只檢查簽章。Python 發行工具使用 cryptography 再依標籤原始碼的公鑰核對。參考 [RSACng](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.rsacng.-ctor)。
4. 確定本機檢查通過後使用 `--publish`。腳本會核對指定的公開儲存庫與可見度和遠端提交，建立 Release，從已驗證的 ZIP 取出同一個 EXE，附上 EXE、Windows ZIP、只列 ZIP 的 SHA256SUMS.txt 與分離式簽章，並逐一下載核對。預覽標籤會建立 Pre-release。現有版本可用 `--verify` 單獨驗證，不覆寫附件。

```powershell
$tag = 'v1.23.0'
New-Item -ItemType Directory -Force ./stable | Out-Null
$zip = "./stable/PuTTY-Workstation-$($tag.Substring(1))-win64.zip"
python windows/publish_release.py $tag $zip --pack-from ./qa/build/release
& ./windows/Sign-Release.ps1 -Package $zip -Sign
python windows/publish_release.py $tag $zip --publish
```

發布後確認輸出包含 `VERIFIED`，交付 Release 和 Windows ZIP 連結。校驗檔用於核對下載內容，發行人簽章另依下節處理。

## 選用的更新包簽署

供發行人操作。請以自己的受信任程式碼簽章憑證簽署完成打包的 ZIP。ZIP 內需有 `PuTTY-Workstation/` 子目錄，包含單一 PuTTY-Workstation.exe 及 LICENCE。切勿分發簽章私鑰。本機 CMS 與 GitHub 的 .zip.sig 分開驗證。

```powershell
& ./test/workstation/windows/Sign-Update.ps1 -Package ./PuTTY-Workstation-update.zip -Thumbprint $certificate.Thumbprint
```

腳本在目前使用者的個人憑證存放區尋找指定的現有憑證，產生同名 `.zip.p7s` 分離式 CMS 簽章並列印發行憑證 SHA-256。使用者須透過獨立可信管道核對該 SHA-256，再填入「工作台設定 → 更新驗證」。程式以 [SignedCms.CheckSignature](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.pkcs.signedcms.checksignature?view=netframework-4.8.1) 與憑證鏈檢查驗證，僅解壓較新版的單一執行檔與授權，保留原版本，不自動執行。此簽章針對 ZIP，與 exe 的 Authenticode 簽章分開。

## 從終端拖到 Windows

tmux 多選測試使用同一分頁的兩個窗格，各自放入同名且內容不同的檔案與資料夾。按住 Ctrl 依序點選多個項目，放開 Ctrl，檢查反白及標題列數量。從未取得焦點窗格中的跨行檔名拖出，核對編號名稱、巢狀內容、空目錄和略過連結。另測點擊切換、選到只剩一個、Esc 清空、單一項目放開 Ctrl 預覽、來源變更及掃描和傳輸中取消。自動化使用 WM_LBUTTONDOWN、WM_LBUTTONUP 的 MK_CONTROL 旗標及獨立的 WM_KEYUP / VK_CONTROL，避免省略放開 Ctrl 的步驟。

在 Linux 執行 `python3 -B test/workstation/windows/remote_copy.py`，核對檔案、目錄、同名、變更偵測、取消及暫存清理。另用 `pane_linux.py` 測試不同 SSH 用戶端、三窗格、同名來源與失效配置。Windows 上從任一反白項目拖到同分頁另一個 tmux 窗格，確認外框、路徑及預設自動改名，測試略過、覆寫、取消及放在分隔線上，核對來源、目的地與焦點。再拖到檔案總管確認仍可下載。

1.15 另以兩個可見的 SSH 工作階段測試。記下兩端目錄及測試檔雜湊，再依序核對下列操作。

- 在資料夾名稱上短暫移過、停留半秒及移走。確認提示只在辨識成功後改為子目錄，重新分割後不沿用舊位置。
- 用 Alt 拖曳含空白與單引號的檔名及多選項目。目的窗格應只收到路徑文字，不能多送換行或變更焦點。
- Ctrl + 右鍵比較兩個檔案，涵蓋不同文字、兩張圖片與相同的二進位檔。普通右鍵及 Ctrl + 左鍵預覽仍應可用。
- 跨連線複製同名目錄，核對智慧複製、略過及自動編號。送入背景，從佇列取消傳輸，確認未完成的暫存檔已清理、原檔完整，接著再次傳輸並檢查通知。

PickChecks 在一般終端測試 OSC 7，並用 Ctrl + 左鍵及 Ctrl + Shift + 左鍵從三行路徑拖到相鄰窗格，檢查起點的座標與內容。測試點擊網址只在放開時觸發，拖過網址不開連結，點無法辨識的普通文字不開手動路徑框。另測按下時不預覽、輕微移動後放開預覽及取消捕捉。StreamingChecks 透過 Windows Shell 的 IDropTarget 測試放開修飾鍵、延遲讀取、取消和帶空格的大檔 SHA-256。

手動複測時，在兩個不同目錄中放置同名、不同內容的檔案，開啟 tmux 滑鼠模式，各執行一次 `ls`。從未取得焦點的窗格按 Ctrl + 左鍵拖出，保持按住 Ctrl，跨過另一個窗格後放到檔案總管。再用 Ctrl + Shift + 左鍵拖出，起拖後放開 Ctrl + Shift。核對檔案內容與焦點。重複測試中文檔名、跨行路徑、Esc 取消及按住 Shift 時放開左鍵。後者在檔案總管可能不接受複製。

資料夾測試將面板目錄設在其他位置，使用終端來源列舉兩層遠端目錄，透過 Windows Shell 寫入本機測試資料夾，核對中文檔名、空目錄、雜湊及總進度。測試也涵蓋重複讀取、掃描中止、列舉後按 Esc、資料傳輸中取消。手動複測時，兩個窗格分別執行 `ls -p`，各拖出同名資料夾並驗證內容。加入空檔、隱藏檔和指回父目錄的測試連結，確認略過連結且不影響其他項目。請分別在掃描與傳輸時按「取消」，再下載另一個項目，確認通道仍可用。

## 混合拖入 tmux 窗格

PaneChecks 將 SFTP 面板固定在另一個目錄，向非作用中窗格傳送兩個資料夾及單一檔案。測試站獨立核對子目錄、空目錄、隱藏檔、中文檔名、空檔和同名衝突。另測掃描後取消及連線更換。手動複測時，請用合成檔案拖到不同工作目錄的左右、上下窗格，核對確認框與遠端結果。試著在確認前切換焦點，確認上傳位置保留且不回填。大檔傳輸途中按取消，確認後續項目未建立且同一連線仍能繼續傳輸。

## 1.23.0 升級與輸入測試

在 Linux 執行 `python3 -B test/workstation/windows/studio_test.py`。檢查連續 12 次寫回後的新版本、雜湊、衝突、前綴長度邊界、來源改變和暫存檔清理。Windows 測試使用獨立的測試帳號或隔離桌面與暫存資料目錄。

1. 在 SFTP 及終端檔名選單開啟本機同步。分別以記事本和 VS Code 連續儲存，核對 BOM、換行、模式和寫回內容。用另一個 SSH 分頁更改同一檔案，再存本機內容。確認同步停止、兩份內容都保留，並檢查「比對遠端」。
2. 在佇列傳輸檔案，中途暫停、退出程式並重新啟動。以不同帳號確認不能接手，再用原連線從「找回中斷傳輸」續傳。檢查原始 SHA-256、暫存檔長度、最後雜湊與正式檔名。另測本機到遠端、遠端到本機、雙分頁中繼。
3. `FeatureChecks.cs` 的迴歸測試經 SFTP 測試伺服器注入一次讀取中斷。驗證自動重試次數、首個讀取位移、同長度改檔、手動暫停、恢復紀錄遭修改及成功後清理。確認目的檔已存在或已傳內容不符時停止。

工作台測試在本機 SSH 開啟滑鼠報告，檢查遠端按鍵優先時 Ctrl + 左鍵的 SGR 按下與放開報告各出現一次、Ctrl + V 的位元組、本機接管時的按鍵及滾輪隔離，並驗證切回後收到 SGR 滾輪報告。測試另模擬 DPI 與電源訊息、螢幕拔除，跑雙向資料夾同步、同名異動、空資料夾與取消。實體裝置切換須另測。

將 $previousExe 設為已驗證的 1.22.0 工作台路徑。MigrationChecks 僅使用暫存的合成資料。1.8、1.9 的更新器要求雙檔，仍須手動升級。從 1.22.0 單檔版升級時，可在產生簽章後用 DistributionChecks 的 --upgrade 參數檢查新版解壓結果。請選用短的暫存目錄以免超過 .NET Framework 路徑長度限制。簽署後的驗證會再次讀取相同套件，並測試錯誤的預期版本。

```powershell
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /out:qa\migration.exe test\workstation\DesktopImage.cs test\workstation\MigrationChecks.cs
& ./qa/migration.exe $previousExe $exe
```

## 1.8.0 起的跳板、指令與發行測試

在 Windows 測試環境跑上述工作台、站台、鍵盤、SFTP、剪貼簿與穩定性項目，並增加以下項目。跳板測試的每一跳只可連到固定的下一台回環測試站。hooks_test.py 使用隔離的互動式 Shell，缺少 Zsh 會顯示 SKIP。請確認兩個 Shell 的結果。保留 $zip 參數供打包後額外驗證。--online 只在要求查詢公開來源時使用，當線上版本相同時下載並核對更新包，拒絕覆蓋目前版本。

```powershell
python test/workstation/windows/jump18.py
wsl.exe -d Ubuntu -- python3 -B test/workstation/windows/hooks_test.py
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /out:qa\distribution-checks.exe test\workstation\DesktopImage.cs test\workstation\DistributionChecks.cs
$exe = './qa/build/release/PuTTY-Workstation.exe'
& ./qa/distribution-checks.exe $exe
& ./qa/distribution-checks.exe $exe $zip
# $extracted 指向這次已驗證的解壓目錄，須包含 EXE 和 LICENCE
& ./qa/distribution-checks.exe $previousExe --upgrade $zip 1.23.0.0 $extracted
& ./qa/distribution-checks.exe $exe --online
```

## 1.7.0 續傳、穩定性與剪貼簿

兩輪測試涵蓋分段續傳、跨 SSH 連線中繼、暫停、SHA-256 與快捷鍵篩選。

```powershell
python test/workstation/windows/soak_test.py
python test/workstation/windows/real_clipboard.py --private-clipboard
```

第一項約六分鐘，使用隔離桌面和臨時回環 SSH。每回合切換方向鍵模式，連續輸出文字並驗證按鍵，主動斷線四次，包含一次短暫關閉測試監聽埠。測試確認每次只建立 Shell，沒有重播啟動指令。第二項使用獨立的非互動視窗站及其真實 Windows 剪貼簿。驗證正式核心的 PNG 與 DIB 貼圖、遠端像素、輸入路徑與還原。查看 qa/private17-result.txt 的兩次還原與 DONE。Windows 若拒絕該視窗站使用剪貼簿，請記錄為未完成，不自動切換到使用者剪貼簿。

## 選用的互動桌面剪貼簿驗證

此項測試會暫時改動正在登入的 Windows 帳戶的剪貼簿，請先確定沒有需要保留的敏感資料，使用空白或簡單純文字剪貼簿。請在互動桌面自行執行下列指令，期間不要複製、切換使用者或關閉測試程序。

```powershell
python test/workstation/windows/real_clipboard.py --real-clipboard
```

測試程式在獨立桌面啟動 `qa/build/release/PuTTY-Workstation.exe`，以本機、單次信任的測試 SSH 連線檢查 Windows PNG 與點陣圖兩種來源。只在記憶體保留能辨識的格式。遇到不支援的格式會在覆寫前停止，遇到外部變更會保留新內容。結果在 `qa/clipboard-result.txt`，需要兩次還原核對和兩次像素比對皆通過且末行為 DONE。此測試以程式送出 Ctrl+V 鍵盤事件，不包含操作剪取工具。
