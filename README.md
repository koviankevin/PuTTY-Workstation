# PuTTY Workstation 0.3.1 · Windows x64 預覽版

解壓縮整個套件，執行 `PuTTY-Workstation.exe`。請保留同一目錄的 `PuTTY-Core.exe`。兩者均未簽章。這是以 PuTTY 0.85 修改的非官方版本。工作台採用 .NET Framework WPF，每個分頁使用一個原生 PuTTY 核心。Windows 11 x64 已驗證。若在另一台電腦執行，需具備 .NET Framework 4.8 與 Visual C++ v14 x64 執行階段。

![分割畫面與 SFTP 檔案總管](screenshots/split.png)

## 0.3.1 的工作區操作

- **收起連線欄**　預設在開啟 SSH 分頁時自動收起。左上角「連線」可展開，「收起」可隱藏，也可按 Ctrl + Shift + B。在連線中手動切換後，換頁時沿用你的選擇。
- **分割畫面**　開啟兩個 SSH 分頁，按右上方的左右或上下分割圖示。拖動分隔線改變比例，點終端或標題切換作用中的站台。再按同方向按鈕會合併，兩條連線都會保留。若只有一頁，工作台會先詢問是否再登入一次。同一台主機要保留遠端工作時，可選擇登入後啟動 tmux，在 tmux 內分割。工作台分割適合並排使用不同主機。
- **拖曳分頁**　抓住分頁標題左右移動，或拖到同一個程式內另一個視窗的分頁列。拖到所有工作台視窗外放開會拆成新視窗。按 Esc 可取消。右鍵選單也能移動分頁。
- **工作區記憶**　選「⋯ → 儲存目前工作區」可立即儲存。關閉含分頁的視窗前也會記住當時開啟的視窗。下次按「還原上次工作區」，先核對主機及登入後啟動的程式，再確認重新連線。還原會保留順序、選取分頁、視窗大小、側欄和分割比例，視窗位置會限制在主螢幕內。自動貼圖改回首次確認。終端歷史、未儲存的輸入和登入狀態不會還原。
- **SFTP 檔案總管**　先登入，選取目標終端，按「SFTP」。路徑欄輸入遠端路徑後按 Enter，或雙擊資料夾。上傳會顯示目的地，下載需選新檔名。檔案總管使用該分頁的 SSH 連線，切換分頁前後請核對右側主機名稱。僅支援 SFTP v3 和 UTF-8 檔名。目錄上限 4,096 項。

## 拖曳檔案和大檔傳輸

- **上傳**　從 Windows 檔案總管拖一個或多個檔案到 SFTP 面板。確認主機、遠端目錄與檔案後開始傳送。上傳到目前開啟的目錄。遇到同名檔或其他錯誤會停止，已完成的檔案會保留。
- **下載**　在 SFTP 清單選取檔案，拖到檔案總管的資料夾。可用 Ctrl 或 Shift 多選，放開前按 Esc 可取消。檔案總管負責處理目的地同名檔案。拖曳只提供複製，遠端來源不會移除。無法直接用於 Windows 的名稱請改用「下載」另存。
- **大檔**　一般 SFTP 檔案已移除單檔 16 MiB 限制。以 256 KiB 分塊，使用 64 位元檔案位置。實際可傳大小仍受磁碟空間、檔案系統、遠端配額和 SSH 伺服器限制。Ctrl + V 圖片的 16 MiB PNG 限制維持不變。
- **進度與取消**　上傳和按鈕下載會在面板顯示進度，可按「取消傳輸」。傳輸會在目前區塊處理後停止。按鈕下載先寫入目的資料夾的暫存檔，成功後才命名且不覆寫。拖出下載由 Windows 檔案總管處理。取消上傳或連線中斷可能留下遠端部分檔案。
- 目前支援一般檔案，不含遞迴資料夾傳輸。

本機工作區使用 `%LOCALAPPDATA%\PuTTYWorkstation\workspace.xml`，可記住最多 12 個視窗、合計 32 個分頁。檔案包含明文站台名稱、主機、帳號、連接埠和偏好，不含密碼、私鑰或傳輸內容。這份快照與站台清單分開，刪除站台不會清除先前快照。若要清除，請在關閉程式後刪除該 XML。

![繁中工作台與兩個本機測試分頁](screenshots/workspace.png)

## 連線與站台

1. 選「新增連線」，分開輸入主機名稱、連接埠和帳號。帳號留空時由 PuTTY 提示。主機欄支援 ASCII 主機名稱、IPv4、未加方括號的 IPv6。帳號支援英數字、點、底線與連字號。
2. 選擇登入後要啟動的程式與貼圖模式。按「連線」開啟暫時分頁，或先按「儲存站台」。首次連線請依照你掌握的主機指紋確認身分。
3. 左側可搜尋站台、帳號或主機。點站台可編輯、另存或刪除，右側箭頭會直接開新分頁。修改連線目的地會把自動上傳改回首次確認。
4. 使用 Win + Shift + S 擷取非敏感圖片，再於目標分頁按 Ctrl + V。請檢查畫面下方的目的地與確認視窗。成功後只送出 PNG 的遠端路徑，不自動送出 Enter。貼文字用 Shift + Insert。
5. 右鍵點分頁或開啟右上角「⋯」，可調整順序、移到另一個既有視窗或另開連線。「移至新視窗」會沿用連線，「再次連線」會另開 SSH 連線。

| 快捷鍵 | 動作 |
|---|---|
| Ctrl + Tab ／ Ctrl + Shift + Tab | 下一個或上一個連線分頁 |
| Ctrl + Shift + B | 展開或收起連線欄 |
| Ctrl + Shift + T | 新增連線 |
| Ctrl + Shift + N | 新增視窗 |
| Ctrl + Shift + D | 將目前分頁移到新視窗 |
| Ctrl + Shift + W | 確認後關閉目前分頁 |
| Ctrl + K | 在工作台表單中搜尋站台 |

新版站台獨立保存在 `%LOCALAPPDATA%\PuTTYWorkstation\sites.xml`。檔案包含明文主機、帳號及偏好，不含密碼或私鑰。它與傳統 PuTTY 的站台清單分開，仍使用 PuTTY 的主機金鑰快取。若要使用既有 PuTTY 站台、代理或自訂金鑰，點「傳統 PuTTY 設定」在獨立視窗開啟。傳統站台不會自動匯入新版。

[Windows 測試和安全檢查](WINDOWS-QA.md) · [Windows 建置及回歸測試](test/workstation/windows/README.md)

## 傳統 PuTTY 視窗操作說明

下列英文選單適用於工作台左下角「傳統 PuTTY 設定」。要直接開啟該介面，可執行 `PuTTY-Core.exe`。

Windows x64 的非官方 PuTTY 0.85 修改版，可在目前的 SSH 連線裡貼上截圖路徑。介面沿用 PuTTY 的英文選單。保留原版軟體，兩者可以並存。

## 第一次使用

1. 開啟「傳統 PuTTY 設定」。本版未經程式碼簽章，請依照公司軟體政策使用。
2. 在 **Session** 輸入主機，或從 **Filter sites** 輸入站台名稱的一部分，選取後按 **Load**。
3. 按 **Open**，依照原有的主機金鑰驗證與公司登入流程連線。
4. 在 Windows 按 **Win + Shift + S** 擷取一張測試圖。在工作站的 Codex CLI 輸入區按 **Ctrl + V**。第一次會顯示目的地主機和連接埠，核對後選 **Yes**。
5. 等候路徑出現在原視窗，例如 `/tmp/putty-0123456789abcdef0123456789abcdef.png`。程式不會替你按 Enter。可以接著輸入「請讀取這張圖，解釋錯誤原因」再送出。

請確認工作站上的應用程式有權讀取圖片路徑。圖片留在工作站，使用完畢請依公司規定清理。不要上傳密碼、私鑰或其他未獲准外傳的內容。

## 站台管理

![站台名稱和搜尋欄](screenshots/sites.png)

在 **Site name** 輸入名稱再按 **Save**。可以載入舊站台、修改目的地並另取名稱儲存。**Filter sites** 會依照站台名稱篩選，清空即可顯示全部。連按兩下站台即可連線。此版共用原版 PuTTY 的 Windows 使用者登錄設定，覆寫或刪除站台也會影響原版。建議初次測試另存新名稱。

## 每個站台的偏好設定

![Workstation 偏好設定](screenshots/workstation.png)

選 **Session → Workstation**，修改後回到 **Session → Save**。

| Clipboard images | 行為 |
|---|---|
| Confirm once per connection | 預設。每次登入後第一次貼圖會詢問，拒絕則不會傳送 |
| Upload automatically | 僅適合受信任的站台。按 Ctrl+V 就傳送圖片 |
| Off | 停用圖片上傳，沿用原版快捷鍵 |

剪貼簿有圖片時優先處理圖片。只有文字時 Ctrl+V 仍是終端原有的控制鍵，貼文字可用 **Shift + Insert**。不需要常駐工具、PSFTP 或另外設定連線共用。

| After SSH login | 遠端行為 |
|---|---|
| Login shell | 保留正常 SSH 登入 |
| tmux | 建立或接回名為 `workstation` 的工作階段 |
| Herdr 或 Codex | 直接啟動對應的遠端程式 |
| tmux + Herdr | 建立或接回 `herdr` 工作階段，新建時執行 `herdr` |
| tmux + Codex | 建立或接回 `codex` 工作階段，新建時執行 `codex` |

這些選項會呼叫 Linux 工作站上的程式。請先確認所需的 `tmux`、`herdr` 或 `codex` 已安裝，且可在 SSH 遠端指令環境的 PATH 中找到。程式結束後會回到登入 shell。自訂 SSH Remote command 優先，停用 PTY 時不套用啟動選項。tmux 預設可按 Ctrl+B 再按 D 離開並保留工作階段。Herdr 本身也能管理終端工作區，可以單獨啟動。

## 上傳限制與故障排除

- 只在 PuTTY 視窗收到 Ctrl+V 時讀取剪貼簿，透過目前 SSH-2 連線的獨立 SFTP v3 通道上傳。主機需允許第二個 session 通道、SFTP，以及在 `/tmp` 建立檔案。無須儲存新密碼。
- 支援剪貼簿 PNG 和 Windows 點陣圖。PNG 上限 16 MiB，點陣圖轉換上限 16,777,216 像素。一次傳一張。等待期間請勿切換遠端程式或 tmux 窗格。
- 檔名由本機隨機產生，要求以 0600 和排他建立模式寫入。SFTP 確認所有區塊寫入並關閉檔案後才貼上路徑。逾時或中斷時可能留下部分檔案。此版不自動清理遠端圖片。
- 路徑指向 PuTTY 登入的 SSH 主機。如果在 shell 中又 ssh 到另一台機器，或進入不同檔案系統的容器，該環境可能看不到此圖。SFTP 被隔離在不同根目錄時也可能發生。
- 已開啟 SSH 封包或 SSH 原始資料記錄時，新版會拒絕啟動圖片上傳。請避免在傳輸途中切換記錄模式。終端日誌仍可能包含主機資訊及貼上的圖片路徑。

## 在 Linux 交叉編譯傳統核心

此步驟只建置原生核心，繁中分頁工作台另依上方 Windows 建置文件產生。

本版以 [PuTTY 0.85 官方發行原始碼](https://www.chiark.greenend.org.uk/~sgtatham/putty/releases/0.85.html) 為基礎。原始封存檔 SHA-256 為 `13fd4db2936d03b73812a7bcc2a658e4dd29cc776a56c3670a7fc6f1a0ee8af8`。上游著作權及授權見 LICENCE。

在 Linux 安裝 CMake、Ninja、Perl 和 x86_64 MinGW-w64 後，於原始碼根目錄執行下列指令。

```sh
cmake -G Ninja -S . -B build -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE="$PWD/cmake/toolchain-mingw.cmake"
cmake --build build --target putty
x86_64-w64-mingw32-strip -o PuTTY-Core.exe build/putty.exe
```

Windows 剪貼簿和登入選項位於 windows/workstation.c，快捷鍵在 windows/window.c，SFTP 通道在 ssh/image-channel.c，設定和篩選在 config.c 及 conf.h。

## 0.1.0 的 Wine 測試紀錄

以下為原版交接時的歷史紀錄。新版 Windows 測試結果見 [WINDOWS-QA.md](WINDOWS-QA.md)。

以 Wine 10、獨立 Xvfb 畫面和只監聽本機的 Paramiko 測試主機驗證。合成圖經 Windows 剪貼簿傳入，測試主機在記憶體內解碼收到的 PNG，記錄終端輸入，不執行傳入的 shell 指令。已測試站台篩選及載入、登入後送出 tmux + Herdr 指令、首次確認、取消、自動上傳、純文字 Ctrl+V、SFTP 停用、建立遭拒和寫入失敗。尚未在原生 Windows 或使用者的工作站測試。遠端工具需在實機上驗證。

在 Linux 原始碼根目錄執行 `sh test/workstation/run.sh` 可對 build/putty.exe 進行回環測試。需要 Wine、Xvfb、xauth、xdotool、MinGW-w64、Python 3、Pillow 和 Paramiko。測試會建立獨立 Wine 目錄，測試後可以清理程式印出的 workstation-test-* 目錄。
