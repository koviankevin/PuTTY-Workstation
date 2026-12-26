# PuTTY Workstation 版本交付

每次交付 Windows 新版時，同步提交原始碼、更新 CHANGELOG.md 和 WINDOWS-QA.md、推送對應的版本標籤，並在同一個私人 GitHub 儲存庫發布 Release。使用已通過驗證的 Windows x64 免安裝 ZIP 和只列該 ZIP 的 SHA256SUMS.txt。保留歷史版本，預覽版標為 Pre-release。單純文件或發版工具維護沿用既有程式版本。

依 [Windows 發版步驟](test/workstation/windows/README.md#發行-windows-版本) 使用 `windows/publish_release.py`。交付前核對遠端標籤、下載附件與雜湊，回報 Release 和 Windows ZIP 連結及尚未實測的項目。除非使用者明確要求變更，不公開儲存庫，不上傳本機站台、金鑰、測試資料或個人設定。
