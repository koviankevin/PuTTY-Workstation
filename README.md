# PuTTY Workstation 1.1.0 · Windows x64 正式版

[下載 Windows x64 免安裝包](https://github.com/koviankevin/PuTTY-Workstation/releases/download/v1.1.0/PuTTY-Workstation-1.1.0-win64.zip) · [所有版本與 SHA-256 校驗檔](https://github.com/koviankevin/PuTTY-Workstation/releases)

請先登入有權讀取此儲存庫的 GitHub 帳號。在 Release 附件中選擇檔名以 `-win64.zip` 結尾的完整套件。

把 ZIP 完整解壓縮到新資料夾，開啟 `PuTTY-Workstation.exe`。請保留同一目錄的 `PuTTY-Core.exe`。這是以 PuTTY 0.85 修改的非官方版本，兩個執行檔均未簽章。在 Windows 11 x64 測試，需 .NET Framework 4.8 與 Visual C++ v14 x64 執行階段。

[版本紀錄](CHANGELOG.md) · [Windows 測試和安全檢查](WINDOWS-QA.md)

本版在 Windows 11 以測試圖片核對上傳和路徑。受測試環境限制，尚未完成 Windows 系統剪貼簿的端到端驗證。使用前請先以無敏感資料的小圖核對。

## 連線後只看終端機

![已連線的終端機](screenshots/terminal.png)

**按 Ctrl + Shift + P**，或在視窗標題列按右鍵選「工作台選單」。按 Esc 收起選單。一般點擊、選字、右鍵和滾輪保留原有 PuTTY 與 tmux 行為。工作台另使用 Ctrl + Shift + 左鍵預覽檔案。

![常用操作選單](screenshots/menu.png)

- 換連線用 Ctrl + Tab。按 Ctrl + Shift + B 可以叫出分頁、工具列、連線欄與狀態列，再按一次收起。分割時保留兩邊的主機名稱。
- **Shift + ←** 預設傳出 `ESC [ 1 ; 2 D`，遠端切到應用程式游標模式時仍會保留 Shift。若舊工具需要傳統行為，在「進階設定 → 指令與快捷鍵 → Shift／Ctrl／Alt ＋ 方向鍵」選「PuTTY 傳統模式」，儲存並重新連線。遠端程式和 tmux 仍可自訂按鍵。參考 [PuTTY Keyboard 設定](https://the.earth.li/~sgtatham/putty/0.85/htmldoc/Chapter4.html#config-sharrow)。

## tmux 工作台

![跨主機預覽 tmux 工作階段](screenshots/tmux.png)

1. 在不同分頁或視窗連上主機。按 **Ctrl + Shift + P → tmux 工作台**，確認要查詢的連線。每個分頁沿用自己的 SSH 連線，查詢預設 tmux 伺服器，需允許 SSH 命令通道。
2. 點左側工作階段，右側顯示作用中窗格的文字快照、程式和目錄。按「更新畫面」重新讀取。預覽不會切換遠端窗格或送入按鍵。選取畫面內的檔名後按「預覽檔案」可核對路徑，按「在新分頁接回」會另行登入。
3. 想在下次還原時接回同一份工作，先點「還原時接回」，再按「儲存工作區」。每個連線分頁可指定一個工作階段，若要同一主機的多個工作階段，請分別開分頁。到「工作台設定 → 備份與還原」可啟用每次啟動程式時的還原詢問。還原會重新登入並比對 tmux 編號與建立時間，失效時顯示提示並回到登入 shell。工作區不會重新啟動已結束的遠端工作。

### Claude Code 和 Codex 提醒

在 tmux 工作台點選工作階段後按「開啟通知」，也可以從常用操作選「本分頁完成與等待通知」。遠端程式仍由你自行啟動。前者約每 5 秒以 SSH 讀取一次作用中窗格，後者讀取該分頁的終端文字。檔案傳輸時會延後，關閉面板後繼續，工作台鎖定時暫停，斷線後停止。可個別關閉或在 tmux 工作台按「停止所有通知」。

程式用目前指令名稱、畫面標題、確認提示、忙碌狀態和輸出變化推測是否需要回應。通知只帶狀態、站台名稱及可辨識的工作階段編號與工具名稱。未連接 AI 服務 API，不會自動批准操作。不同語言、介面、分割窗格和長時間安靜的工作都可能造成漏報或誤報。需要確切的指令結束訊號時可使用下方的響鈴功能。

### 從 ls 或工具輸出預覽檔案

按住 **Ctrl + Shift 再用左鍵點檔名**。支援 PNG、JPEG、GIF、BMP 和 64 KiB 以內的 UTF-8 文字。可辨認同一行內帶引號的空格檔名。選取 `Read(src/main.py:42)` 或含行號的檔案參照時，會先提供可編輯的路徑。

- 在工作台啟動或接回的 tmux 中，依目前的窗格座標和 `pane_current_path` 解析相對路徑。點選絕對路徑或符合單一目錄時可直接預覽。只在主動點擊後讀檔，不會執行輸出中的指令。
- 手動進入 tmux、捲動記錄、切換目錄、`ls 子目錄`、非標準狀態列與巢狀 SSH 都可能讓畫面對應到不同路徑。程式無法確認時，請核對目錄。可用的提示包括 tmux、shell 的 OSC 7 以及 SFTP 目前目錄。也可按 Ctrl + Shift + P → 預覽檔案，自行填入遠端路徑。
- 僅透過這條 SSH 連線的 SFTP 讀取，SFTP 必須能列出所在目錄並讀取目標。圖片沿用下方預覽限制。文字以純文字顯示，不執行程式或開啟本機檔案。

## 第一次連線

![首頁與收藏站台](screenshots/home.png)

1. 輸入主機名稱或 IP，預設使用 SSH 連接埠 22。使用者名稱留空時，PuTTY 會在連線時詢問。站台名稱預設使用主機名稱。
2. 按「連線」可直接開啟分頁。核對 SSH 主機指紋後再登入。需要保留設定時，按「儲存站台」。
3. 點左欄的站台可編輯、另存或刪除，點右側箭頭可連線。搜尋欄可查站名、群組、帳號或主機。右鍵點站台可切換收藏、開啟設定，或單次改用 tmux、Herdr、Codex CLI 登入。
4. 連線後自動收起管理介面。要拖曳分頁或編輯站台，按 Ctrl + Shift + B 展開。

## 進階設定

![每個站台的進階設定](screenshots/advanced.png)

按「進階設定」調整目前表單，按「套用」返回，再按「儲存站台」或「更新站台」。變更從下次連線生效。

| 分類 | 可以調整的項目 |
|---|---|
| 連線與登入 | 登入 Shell、tmux、Herdr、Codex CLI 或兩種 tmux 組合。可挑選本機 `.ppk`、允許或停用 Pageant 驗證。代理程式轉送預設關閉。選用自動重連時，已登入連線異常中斷會在 5 秒後嘗試一次，仍會驗證主機與帳號。 |
| 站台與分頁 | 設定群組、收藏和六種分頁顏色。標記為正式機會顯示紅色警示，開新連線時會要求確認。 |
| 終端外觀 | 四種等寬字型，8 至 32 pt，午夜藍、白晝、綠磷光或暖琥珀配色。視窗不透明度 70% 至 100%，跟隨作用中分頁。 |
| 貼圖與清理 | 設定 Ctrl + V 貼圖策略、預覽裁切、遠端圖片目錄與清理時間。更改主機、帳號或連接埠時，自動貼圖會回到首次確認。 |
| 指令與快捷鍵 | 儲存最多六個單行指令、啟用 Ctrl + F 搜尋或終端響鈴的 Windows 通知。常用指令會明文儲存，請勿填入密碼、令牌或私鑰。 |

## 連線中的工具

![分割畫面與 SFTP 檔案總管](screenshots/split.png)

- **搜尋終端**　按 Ctrl + Shift + F 可搜尋當下的畫面和捲動記錄，最多約一百萬字。Enter 到下一筆，Shift + Enter 回上一筆。預設保留 Ctrl + F 給遠端程式。
- **分割畫面**　開啟兩個 SSH 分頁，選「工具 → 左右分割／合併」或「上下分割／合併」。拖動分隔線調整比例，點終端或標題切換主機。再選相同方向即可合併並保留兩條連線。若只有一頁，工作台會先詢問是否再登入一次。
- **tmux 工作階段**　確認後使用同一條 SSH 連線查詢遠端 tmux 清單。選取工作階段會先確認，再以新分頁登入並接回該編號。需遠端已安裝 tmux 並允許 SSH 命令通道。
- **主機資源監控**　確認後每 6 秒更新 Linux CPU、記憶體、家目錄所在磁碟與第一張 NVIDIA GPU 的使用率。依賴 `/proc`、`df` 和 `nvidia-smi`，缺少資料的欄位會標示「無資料」。關閉面板即可停止更新。
- **為目前指令加上完成通知**　在 Linux shell 輸入指令後、按 Enter 前選這一項。確認後會在游標處填入 ` ; printf '\a'`，由你按 Enter。下次收到終端響鈴就會通知，也可以從工具選單取消單次通知。其他程式響鈴也可能觸發。長期啟用響鈴通知的站台會合併 10 秒內的重複通知。
- **傳輸紀錄**　顯示該分頁最近 100 筆結果，只保留在記憶體中。

## 連接埠轉送

按 Ctrl + Shift + P，選「連接埠轉送」。每條規則沿用作用中分頁的 SSH 連線。監聽埠和目的埠可以不同，目的地主機填 IPv4 或 DNS 名稱。

![轉送管理](screenshots/forwarding.png)

| 方向 | 操作範例 |
|---|---|
| 本機 → 遠端（-L） | 在 Windows 連到 `127.0.0.1:8888`，由 SSH 主機連到它看到的 `127.0.0.1:8000`。 |
| 遠端 → 本機（-R） | 在 SSH 主機連到 `127.0.0.1:9000`，由 Windows 連到它看到的 `127.0.0.1:7000`。 |

核對主機和服務後按「開始轉送」。本機只監聽 127.0.0.1。遠端也要求只監聽 127.0.0.1，但伺服器的 [GatewayPorts 設定](https://man.openbsd.org/sshd_config.5#GatewayPorts) 可能改變實際範圍。只轉送已授權的服務。遠端確認前可取消等待，確認後可停止接受新連線。已建立的通道可能持續至連線中斷。關閉面板仍會轉送，SSH 中斷後不會自動重開。

使用手機時，請先確認 Windows 或 SSH 主機能連到手機服務的 TCP 位址。這個面板不會設定 USB、ADB 或手機網路，也不會讓手機直接連入 Windows 的回環位址。

## Linux 圖形視窗

按 Ctrl + Shift + P 選「Linux 圖形視窗」，確認後在獨立的 WSL Ubuntu 視窗以 [OpenSSH -X](https://man.openbsd.org/ssh.1) 重新連線。核對主機指紋、登入，再輸入 `gvim` 或其他 X11 程式名稱。畫面經 [WSLg](https://learn.microsoft.com/en-us/windows/wsl/tutorials/gui-apps) 顯示，不用另開 Xming。

需要名為 Ubuntu 的 WSL 發行版、WSLg、OpenSSH、xauth 和允許 X11 轉送的遠端環境。使用 WSL 自己的設定、金鑰與主機信任紀錄。帳號留白時由 OpenSSH 決定登入名稱。工作台鎖定不會遮蓋這些獨立視窗。只對受信任的主機啟用。此入口停用代理程式轉送，使用受限的 X11 模式，部分 EDA 或 3D 程式可能不相容。

## 分頁與工作區

- 抓住標題可拖動排序或移至同一程式的其他視窗。拖出工作台視窗可拆成新視窗，Esc 取消。右鍵點分頁可再次連線、分割、移動或關閉。按「⋯ → 所有分頁」可跳到指定主機。
- 「⋯ → 儲存目前工作區」記住最多 12 個視窗、合計 32 個連線的排列、選取分頁、視窗大小、連線欄和分割比例。關閉有分頁的視窗時也會儲存。按「還原上次工作區」會先列出目的地與啟動模式，經確認後重新登入。自動貼圖改回首次確認。終端歷史、尚未送出的輸入與已登入狀態不會還原。
- 同一台主機上要保留工作，可選 tmux 登入後在遠端分割。工作台分割適合同時查看不同主機。

## SFTP 檔案與資料夾

- 點選目標分頁後按「SFTP」，核對面板上的主機。可輸入遠端路徑後按 Enter，雙擊資料夾或按「新增資料夾」。使用目前的 SSH 連線，需要伺服器允許額外的 SFTP v3 通道和 UTF-8 檔名。
- **快速預覽圖片**　選取 PNG、JPEG、BMP 或 GIF，按空白鍵、雙擊或按「預覽圖片」。可切換原尺寸和符合視窗，按 Esc 關閉。透過 SFTP 讀到記憶體，顯示第一幀。預覽限 32 MiB 和 3,200 萬像素，超過時仍可按「下載」取得原檔。
- **上傳**　從 Windows 檔案總管拖入檔案或整個資料夾，確認主機與目錄後才開始。會保留子目錄和空資料夾。遇到同名項目或錯誤會停止，已建立的項目會保留。
- **下載**　拖到 Windows 檔案總管。可用 Ctrl 或 Shift 多選，放開前按 Esc 取消。只提供複製，同名處理由檔案總管決定。也能選取單一檔案或資料夾按「下載」，這種方式不覆寫同名項目。
- **大檔與進度**　一般檔案沒有 16 MiB 上限，分塊大小為 256 KiB，使用 64 位元檔案位置。可傳大小仍受檔案系統、磁碟空間和伺服器限制。上傳和按鈕下載會顯示進度，可按「取消傳輸」。中斷上傳可能留下部分檔案。拖出下載由檔案總管顯示進度。
- **目錄限制**　每個目錄最多列出 4,096 項。遞迴傳輸單次最多 10,000 項、50 層子目錄。請排除連結、重新分析點及特殊檔案。拖出與資料夾下載還需要 Windows 可用的檔名，且相對路徑少於 260 個字元。大型目錄在開始拖出前需先取得清單。

## 貼上圖片和文字

1. 用 Win + Shift + S 擷取無敏感資料的圖片，切到正確的 SSH 分頁按 Ctrl + V。預設每次連線首次詢問。上傳成功才填入 PNG 路徑，請自行按 Enter。貼文字用 Shift + Insert，含換行時會先確認。
2. 啟用預覽後，可拖曳框選裁切區域，再選原尺寸、75%、50% 或 25% 縮圖並重新壓縮為 PNG。剪貼簿 PNG 上限為 16 MiB，預覽及點陣圖轉換上限為 16,777,216 像素。
3. 預設存入 `/tmp`，可改成已存在、可寫入的絕對路徑，例如 `/home/me/images`。每段目錄名只接受英文、數字、點、底線和連字號。自訂目錄或啟用清理會逐張預覽。
4. 清理預設關閉，可選 10 分鐘、1 小時或 24 小時。只有**原 SSH 連線仍開啟**時才會嘗試刪除本次成功上傳並追蹤的圖片路徑。連線中斷、關閉分頁或清理失敗時，可能仍須自行刪除。請勿用其他檔案取代這些路徑。

## 工作台設定與資料

![工作台設定](screenshots/settings.png)

- **安全性**　開啟 Windows Hello 前先驗證裝置。可在「⋯」手動鎖定，或在 Windows 閒置 5、10、15、30 分鐘後自動鎖定。只遮蔽本次執行的工作台視窗，連線持續運作。傳統 PuTTY 獨立視窗不在範圍內。離開電腦時請用 Win + L。
- **備份與還原**　以 Windows DPAPI 加密站台和上次儲存的工作區，產生 `.pwb`，請在原電腦、原 Windows 帳戶還原。還原前會確認取代範圍。不含私鑰檔、Windows Hello、更新信任設定與傳統站台。
- **更新驗證**　可手動選擇具有同名 `.zip.p7s` 簽章的 ZIP，或指定本機資料夾，在啟動時尋找 `PuTTY-Workstation-update.zip` 及其簽章。須提供可信來源的發行憑證 SHA-256 指紋。驗證成功的較新版本會解壓到 `%LOCALAPPDATA%\PuTTYWorkstation\Updates`，由你選擇何時開啟。本版未附發行憑證或線上更新來源。GitHub Release 的 ZIP 請手動解壓到新資料夾。
- **本機檔案**　`%LOCALAPPDATA%\PuTTYWorkstation` 下的 `sites.xml`、`workspace.xml` 及 `desktop.xml` 以明文保存站台、工作區和工作台選項，可能含帳號、主機、私鑰路徑和常用指令。程式不記錄登入密碼或私鑰內容。刪除站台不會清除先前的工作區快照。
- **傳統站台**　「傳統 PuTTY 設定」在獨立視窗開啟完整設定。兩種介面各自保存站台，使用相同的 PuTTY 主機金鑰快取。

## 快捷鍵

| 快捷鍵 | 動作 |
|---|---|
| Ctrl + Tab ／ Ctrl + Shift + Tab | 下一個或上一個連線分頁 |
| Ctrl + Shift + P | 常用操作選單 |
| Ctrl + Shift + B | 展開或收起管理介面 |
| Ctrl + Shift + T ／ N | 新增連線或視窗 |
| Ctrl + Shift + D ／ W | 移到新視窗或確認關閉分頁 |
| Ctrl + K | 在工作台表單中搜尋站台 |
| Ctrl + Shift + F | 搜尋終端快照 |
| Ctrl + Shift + 1 到 6 | 確認後填入常用指令，不送出 Enter |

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
- 檔名由本機隨機產生，要求以 0600 和排他建立模式寫入。SFTP 確認所有區塊寫入並關閉檔案後才貼上路徑。逾時或中斷時可能留下部分檔案。傳統視窗不自動清理遠端圖片。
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

以 Wine 10、獨立 Xvfb 畫面和只監聽本機的 Paramiko 測試主機驗證。合成圖經 Windows 剪貼簿傳入，測試主機在記憶體內解碼收到的 PNG，記錄終端輸入，不執行傳入的 shell 指令。已測試站台篩選及載入、登入後送出 tmux + Herdr 指令、首次確認、取消、自動上傳、純文字 Ctrl+V、SFTP 停用、建立遭拒和寫入失敗。此段僅記錄早期的 Wine 測試。遠端工具需在實機上驗證。

在 Linux 原始碼根目錄執行 `sh test/workstation/run.sh` 可對 build/putty.exe 進行回環測試。需要 Wine、Xvfb、xauth、xdotool、MinGW-w64、Python 3、Pillow 和 Paramiko。測試會建立獨立 Wine 目錄，測試後可以清理程式印出的 workstation-test-* 目錄。
