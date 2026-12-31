# WinAITabmonior

在 Windows 11 工作列上持續顯示 **Codex** 與 **Claude** 的 5 小時與每週用量（預設為剩餘的百分比）。

```
(         5H   WK  ) (         5H   WK  )
( Codex  88%  09%  ) ( Claud  63%  28%  )
```

## 使用

從 [Releases](https://github.com/Guest-87/WinAITabmonior/releases/latest) 下載 `AiUsageTaskbar.exe` 後直接執行。不需要安裝，也不需要系統管理員權限（使用 Windows 11 內建的 .NET Framework 4.8）。

- **滑鼠停在上面**：顯示重置時間與更新時間
- **左右拖曳**：移動位置
- **拖曳左右邊緣**：調整寬度，也可以用右鍵選單的「寬度」
- **右鍵 → 顯示項目**：分別勾選 Codex 與 Claude 的 5 小時、每週用量；兩項都取消的 AI 不會顯示，也不會查詢
- **右鍵 → 數字代表**：切換「剩餘」（預設，與 Codex 官方畫面相同）或「已用」，兩家一起套用
- **右鍵 → 字型、字型大小、字重**：預設是 Yu Gothic UI、大、粗體
- **右鍵**：立即更新、開機時自動啟動、登入 Claude、回到預設位置、結束

剩餘 30% 以下顯示橘色，10% 以下顯示紅色。灰色代表資料可能不是最新，`–` 代表沒有資料。

## 資料來源

| | 登入資料 | 查詢 | 間隔 |
|---|---|---|---|
| Codex | `~/.codex/auth.json` | `chatgpt.com/backend-api/wham/usage`，失敗時改讀本機的 session 紀錄 | 3 分鐘 |
| Claude | `~/.claude/.credentials.json` | `api.anthropic.com/api/oauth/usage` | 5 分鐘 |

- 需要先在這台電腦登入 Codex 和 Claude Code。Claude 桌面版的登入不會共用給其他程式，所以只用桌面版的人要按右鍵選「登入 Claude…」登入一次。
- 登入憑證只會讀取，並且只送到上表的官方主機；程式不會修改、記錄或另存憑證。
- 程式不會自行更新過期的登入。Claude 的登入過期時，會在背景執行 `claude -p /usage`，由 Claude Code 自己更新（不耗用量）。如果仍顯示「登入已過期」，開啟一次該工具即可。
- 這兩個查詢網址都不是公開文件化的 API，官方改版後可能失效。

位置、寬度、顯示項目、文字設定與最後一次的百分比存在 `%LOCALAPPDATA%\AiUsageTaskbar\state.json`。

## 建置與測試

需要 .NET SDK 8 以上：

```
dotnet build src -c Release -o dist
dotnet run --project tests
```

疑難排解：`AiUsageTaskbar.exe --check result.txt` 會查詢一次並把結果寫入檔案，內容不含憑證。
