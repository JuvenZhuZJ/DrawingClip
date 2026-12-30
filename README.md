# DrawingClip

[English](#english)

**[下載安裝程式 DrawingClipSetup.exe](https://github.com/JuvenZhuZJ/DrawingClip/raw/claude/intelligent-volta-dj3xqs/download/DrawingClipSetup.exe)** (AutoCAD 2019–2027)

AutoCAD 外掛：在模型空間畫剖面時，用「剖面框」暫時只顯示平面圖的指定範圍。原圖元完全不變，剖面、標註和其他圖照常顯示。

> **驗證狀態**：AutoCAD 2019–2027 的各版本都已編譯通過，幾何運算有自動測試，安裝程式已在 Linux 的 Mono 上測過。載入與指令流程已在 AutoCAD 2027 執行過，顯示裁剪已由使用者初步試用；**鎖點尚未在 AutoCAD 內確認**。正式使用前，請先在空白圖執行 `DRAWINGCLIPTEST`，再做下方的手動驗收。

## 使用方式

**新增剖面框**：

1. 選取平面圖物件，按 Enter。畫面上出現涵蓋這些物件的橙色框。
2. 點一下切線要通過的位置 (可用物件鎖點)。
3. 移動滑鼠決定方向：左右移動為水平，上下移動為垂直。點一下確定。
4. 點選要保留的一側 (綠色外框)。打紅叉的另一側立即隱藏。

切線沿目前 UCS 的水平、垂直方向；斜的剖切線請先旋轉 UCS。要縮成窄帶，再拖動剖面框的其他邊即可。未選取的物件不受影響。一張圖可以有多個剖面框，各自調整、各自還原。

**調整或刪除**：沒有執行指令時，直接點圖面上的橙色框線：

- 游標停在框線上時，框線變紅，此時點一下 (或雙擊) 即可。
- 控制點的大小、顏色沿用 AutoCAD 的掣點設定 (`GRIPSIZE`、`GRIPCOLOR` 等)。
- 游標碰到方塊時會變色，十字游標跳到方塊中心，點一下選取、移動、再點一下放下；也可按住拖動。
- 中央方塊用來移動整個框。沒點在方塊或圖示上時不會有動作。
- 點邊外側的雙箭頭，將框翻到那一側，大小和物件不變。
- 點左上角的十字箭頭，接著用 AutoCAD 的 `MOVE` 將所有物件 (包括隱藏的部分) 連同框一起移動。
- 點叉叉下方的眼睛，暫時完整顯示這個框的物件 (框變成虛線、眼睛閉上)；再點一次恢復裁剪。
- 點紅色叉叉刪除這個剖面框。
- 按 Enter 完成，按 Esc 取消。

拖動時會使用目前開啟的物件鎖點 (端點、交點等；F3 開關)，可將角或邊對齊圖面。

| 按鈕 | 指令 | 作用 |
|---|---|---|
| 新增剖面框 | `DRAWINGCLIP` | 選取物件，定出切線和保留的一側。選取時直接按 Enter，沿用上一個框的物件。 |
| 調整範圍 | `DRAWINGCLIPEDIT` | 調整或刪除剖面框；有多個時先點選一個。 |
| 反轉 | `DRAWINGCLIPFLIP` | 點選一條框邊，將剖面框翻到該邊的另一側。 |
| 加入物件 | `DRAWINGCLIPADD` | 有物件沒被裁掉時：選取它，加入剖面框。若它已在裁剪中，會列出圖元資訊和繪製狀態供除錯。 |
| 暫時顯示 | `DRAWINGCLIPTOGGLE` | 全部剖面框一起切換：暫時完整顯示所有物件，框改為虛線；再按一次恢復裁剪。 |
|  | `DRAWINGCLIPMOVE` | 選取剖面框的所有物件並啟動 `MOVE`，和框上的十字箭頭相同。 |
|  | `DRAWINGCLIPUNGROUP` | 解散剖面框物件的組，不影響剖面框。 |
| 還原顯示 | `DRAWINGCLIPREMOVE` | 還原選定的剖面框。 |
| 還原顯示 ▾ 全部還原 | `DRAWINGCLIPOFF` | 還原目前圖檔的所有剖面框。 |
| 功能檢查 | `DRAWINGCLIPTEST` | 僅限空白圖。建立驗收圖形，用 AutoCAD 的鎖點和選取功能逐項檢查。 |
| 檢查更新 | `DRAWINGCLIPUPDATE` | 從 GitHub 檢查新版本，下載並核對後，等 AutoCAD 關閉即自動安裝。 |

新增、調整、反轉、還原剖面框等動作都可用 AutoCAD 的復原 (`U`、Ctrl+Z) 和重做 (`REDO`) 退回或重做，和一般繪圖動作依序排列。關閉圖檔後紀錄即清除。

若點框線沒有反應：點一次框線後執行 `DRAWINGCLIPINFO`，並回報顯示的內容。

新增剖面框時，選取的物件會組成一組，點一個即選取全部，移動時不會漏掉隱藏的部分。這只由外掛記住，不寫入圖檔；刪除剖面框後仍保留，直到關閉圖檔。用 `DRAWINGCLIPUNGROUP` 解散，或按 Ctrl+Shift+A 切換群組選取，以便單獨選取物件。

整批移動物件時 (過半數物件的位移相同)，剖面框自動跟著移動，復原 (`U`) 也一樣。旋轉、縮放不會跟著改變，請事後調整範圍。

選取時直接按 Enter 沿用上一個框的物件，可在同一平面圖切另一處，每個框內的部分都會顯示。直接點選已裁剪的物件時，新框只包括看得見的部分，並在其上再裁剪；刪除新框後恢復原本的裁剪。

## 建置

需要 Windows 或 Linux 上的 .NET SDK。AutoCAD SDK 由 NuGet (`AutoCAD.NET`) 自動下載。

```bash
dotnet build src/DrawingClip.Installer -c Release
```

```bash
dotnet test tests/DrawingClip.Tests
```

| AutoCAD | 輸出資料夾 | 需要的 SDK |
|---|---|---|
| 2019–2020 | `net47` | .NET 8 SDK 以上 |
| 2021–2024 | `net48` | .NET 8 SDK 以上 |
| 2025–2026 | `net8.0-windows` | .NET 8 SDK 以上 |
| 2027 | `net10.0-windows` | .NET 10 SDK (較舊的 SDK 會自動略過此版本) |

結果是 `dist/DrawingClipSetup.exe`，單一檔案內含所有版本。發布新版時，將它複製到 `download/`，並更新 `download/version.txt` (第一行版本、第二行安裝檔 SHA-256、其餘為更新說明，先中文、後英文，中間以單獨一行 `---` 分隔)，再提交到預設分支；各電腦的「檢查更新」即可取得。儲存庫必須維持公開，否則檢查更新會失敗。未安裝 .NET 10 SDK 時，做出的安裝程式不含 AutoCAD 2027 版本。

## 安裝

1. 關閉 AutoCAD，雙擊 `DrawingClipSetup.exe`，按「安裝」。它會自動將檔案放到正確的資料夾，不需要系統管理員權限。
2. 開啟 AutoCAD，上方功能區會出現「剖面框」索引標籤。

- 安裝程式沒有數位簽章。Windows 若顯示「已保護您的電腦」，按「其他資訊」→「仍要執行」。
- AutoCAD 若詢問是否載入 `DrawingClip.dll`，選「永遠載入」。
- 看不到功能區時，輸入 `RIBBON` 開啟。
- 更新：按功能區的「檢查更新」。移除：執行安裝程式並按「移除」。
- 只安裝給目前登入的 Windows 使用者；每位同事各執行一次。AutoCAD LT 不支援 .NET 外掛。

手動載入 (除錯用)：執行 `NETLOAD`，選取 `dist\DrawingClip.bundle\Contents\<對應版本>\DrawingClip.dll`。

**卸載**：AutoCAD 無法在執行中卸載 .NET 外掛。`DRAWINGCLIPOFF` 會清除該圖的狀態；所有圖檔都清除後，覆寫與事件註冊也會全部解除。若要完全移除，關閉 AutoCAD 後用安裝程式移除。

## 做法與取捨

外掛使用 AutoCAD 的覆寫 (Overrule) 機制，在顯示和鎖點時攔截選取的原圖元：

| 元件 | 作用 |
|---|---|
| `ClipDrawOverrule` | 只畫出窄帶內的部分，沿用原圖層、顏色、線型、線寬。 |
| 裁剪邊界 | 圖塊、文字、標註等由 AutoCAD 以裁剪邊界切開，機制和 `XCLIP` 相同，但不寫入圖檔。跨越邊界的文字會被切斷。 |
| `ClipSnapOverrule` | 端點、中點、中心點、四分點、垂點、切點、最近點只由可見部分產生。 |
| `ClipIntersectOverrule` | 濾掉落在隱藏部分的交點。AutoCAD 的鎖點介面不含交點，因此另外處理。 |
| `HiddenSnapFilter` | 最後一道檢查：來自裁剪物件、但落在窄帶外的鎖點一律退回游標位置。 |

考慮過的其他做法：

| 做法 | 不採用的原因 |
|---|---|
| 暫時圖形 (Transient) | 不是資料庫圖元，沒有可靠的物件鎖點；仍須另外隱藏原圖並自行提供鎖點。 |
| 隱藏原圖，加入暫時的真實切段 | 鎖點最可靠，但會改動圖檔、復原紀錄及存檔內容；若當機或中途存檔，切段可能留在圖中。這是覆寫鎖點在你的版本失效時的備案。 |
| 圖塊加 XCLIP、修剪 | 違反保留普通圖元的條件。 |

### 行為說明

- **端點**包含原端點，以及窄帶邊界上的切點。
- **中點**是原線段的真正中點，只在可見時提供。**圓心**落在窄帶外時不提供。
- 線型圖樣會從切點重新起算，虛線的間隔位置可能與完整圖形不同。
- 交點過濾在 `TRIM`、`EXTEND`、`FILLET`、`CHAMFER`、`BREAK`、`HATCH`、`BOUNDARY` 中停用，避免因看不到真實交點而改錯原圖。

- 裁剪期間以橙色框標示範圍。框是暫時圖形，不入圖檔、不能選取、不會出圖。

### 各類物件的裁剪方式

| 物件 | 方式 |
|---|---|
| 直線、圓弧、圓、輕量聚合線 | 精確計算，切口可鎖端點 |
| 圖塊 (含動態、巢狀)、外部參考、單行／多行文字、標註、引線、多重引線、填充線、橢圓、雲形線、舊式與 3D 聚合線、複線、實面、建構線、射線、表格、點、面域、3D 實體 | AutoCAD 裁剪邊界 |
| 影像、PDF／DWG 參考底圖、遮罩、第三方外掛物件 (Proxy) | 使用裁剪邊界，但未列入自動檢查，請實際確認 |
| OLE 物件 (貼上的 Excel、Word 等) | 完全在範圍外時隱藏；跨越邊界時可能無法切開 |
| 未選取的物件、裁剪後才新增或複製的物件 | 不裁剪；可用 `DRAWINGCLIPADD` 加入 |

框選物件時，**由左往右**只會選到完全在框內的物件；**由右往左**會選到碰到框的所有物件。長線或大圖塊漏選，通常是這個原因。

### 已知限制

- 每次裁剪或還原都要重生整張圖的所有視埠，大圖會較慢。命令列會顯示更新畫面的秒數；和 `REGENALL` 的時間相近時，就是圖面本身的重生時間。改用單一視埠可明顯加快。
- 裁剪中的物件仍是完整圖元。編輯它們會影響整個物件，選取時掣點也可能出現在隱藏部分。
- 裁剪中**出圖**也會是裁剪後的樣子；出圖前請先執行 `DRAWINGCLIPOFF`。
- 配置視埠也受影響。切換裁剪狀態後若配置畫面未更新，請在該配置執行 `REGENALL`。
- 圖塊內的直線、圓弧、圓、聚合線在切口有端點；橢圓、雲形線、填充線、不等比縮放圖塊內的弧線，切口沒有端點，其原有鎖點仍可用。
- 編輯或單獨移動裁剪中的圖塊後，請調整一次剖面框，切口端點才會更新。
- 複製出來的物件是新圖元，會完整顯示。拖曳預覽可能暫時顯示完整圖形。
- 幾何中心點 (GCE)、延伸與平行追蹤由 AutoCAD 自行計算，不在過濾範圍。
- 針對 2D 線架構平面視圖設計。UCS 可繞 Z 軸旋轉，但必須平行世界 XY 平面。

## 驗收

### 1. 自動檢查

開新的空白圖，執行 `DRAWINGCLIPTEST`。它先確認完整顯示時抓得到帶外鎖點，再確認裁剪中抓不到、還原後又抓得到。預期每行都是「通過」。

若有失敗，請保留命令列輸出和 AutoCAD 版本，那能指出是顯示、端點或交點哪一部分在你的版本行為不同。

### 2. 手動驗收

`DRAWINGCLIPTEST` 結束後會保留圖形：白色為平面圖，紅色水平線代表剖面線。開啟 `OSNAP` 的端點與交點。

| # | 操作 | 預期 |
|---|---|---|
| 1 | `DRAWINGCLIP`，只選**白色**物件；切線通過 `80,-10`，向右移動後點一下，再點上方。接著 `DRAWINGCLIPEDIT`，點上邊中央的藍色方塊，輸入 `80,10`，按 Enter 完成 | 白色物件只剩 y = −10 到 10 的部分；三條紅線完整不變 |
| 2 | 執行 `LINE`，游標移到直線在 `20,10` 的切口 | 出現端點鎖點，座標為 `20,10` |
| 3 | 游標移到直線與紅線的交會處 `20,3` | 出現交點鎖點 |
| 4 | 對圓弧 (中央與右側) 及含弧段的聚合線重複 2、3 | 切口有端點；與 y = 3 紅線相交處有交點；聚合線弧段形狀正確 |
| 5 | 游標移到 `20,50`、`20,30` | 沒有白色直線的端點或交點；紅線自己的鎖點仍可用 |
| 6 | `LIST` 選取可見的直線 | 仍為 LINE，端點為 `20,-50` 與 `20,50`，圖層不變 |
| 7 | 再執行 `DRAWINGCLIP`，出現選取提示時按 Esc | 顯示不變 |
| 8 | 再執行 `DRAWINGCLIP`，選取提示直接按 Enter，分別在切線位置、方向、保留側三個提示按 Esc | 先顯示完整圖形，按 Esc 後恢復步驟 1 的結果 |
| 9 | 再執行，選取提示按 Enter，切線通過 `80,35`，向右移動後點一下，再點上方 | 出現第二個框；白色直線在兩個框內都顯示，中間隱藏 |
| 10 | 執行 `DRAWINGCLIPOFF` | 全部完整顯示，`20,50` 可再次鎖點 |
| 11 | `DRAWINGCLIPOFF` 後，執行 `DRAWINGCLIP` 並在中途按 Esc | 維持完整顯示 |
| 12 | 步驟 1 的狀態下檢查右側 x = 155 的圖塊與 `MMMM` 文字 | 圖塊內的線只剩 y = −10 到 10，切口 `155,10` 可鎖端點；文字不顯示 |
| 13 | 開第二張 DWG，畫線並各自裁剪；在其中一張執行 `DRAWINGCLIPOFF` | 另一張維持裁剪 |
| 14 | 直接點橙色框線，拖動角到圖上端點後按 Enter；再點一次並按 Esc；再點一次並點紅色叉叉 | 角對齊端點，裁切位置和橙色框一致；Esc 後不變；叉叉只刪除該框 |
| 14a | 刪除剖面框後按 `U`；再 `REDO`；連按 `U` 退到新增之前 | 剖面框恢復；再次消失；最後顯示完整圖形 |
| 15 | 裁剪中 `QSAVE`，關閉後重新開檔 | 顯示完整原圖，物件數量和類型不變 |

第 6 步可執行 `REGEN` 再看一次，裁剪應維持不變。

## English

An AutoCAD plug-in (2019 to 2027, any language) that temporarily shows only part of a plan while you draft sections in model space. The original objects are never changed. The interface is Chinese in Chinese AutoCAD and English in every other language.

**Install**: close AutoCAD, run `DrawingClipSetup.exe` and click Install. The **Section Frame** tab appears in the ribbon. Later versions install from **Check for Updates**.

**Create a frame**: click **New Frame**, select the plan objects and press Enter. Click where the cutting line should pass, move the mouse sideways (horizontal) or up/down (vertical) and click, then click the side to keep; the side with the red cross is hidden.

**Change a frame**: with no command running, click its orange line. Squares resize it, the double arrows flip it, the four-way arrow moves it with all its objects, the eye shows its objects in full for now or crops them again, and the red X deletes it. Press Enter when done.

| Button | Command | Purpose |
|---|---|---|
| New Frame | `DRAWINGCLIP` | Add a section frame. |
| Adjust Range | `DRAWINGCLIPEDIT` | Resize or delete a frame. |
| Flip | `DRAWINGCLIPFLIP` | Flip a frame across the edge you click. |
| Add Objects | `DRAWINGCLIPADD` | Add objects that were missed. |
| Show All | `DRAWINGCLIPTOGGLE` | Show everything for now, with frames dashed; click again to resume cropping. |
|  | `DRAWINGCLIPMOVE` | Move a frame with all its objects. |
|  | `DRAWINGCLIPUNGROUP` | Ungroup the objects of a frame. |
| Remove Frame | `DRAWINGCLIPREMOVE` | Remove one frame. |
| Remove Frame ▾ Remove All Frames | `DRAWINGCLIPOFF` | Remove every frame. |
| Self Test | `DRAWINGCLIPTEST` | Check the plug-in in a new, empty drawing. |
| Check for Updates | `DRAWINGCLIPUPDATE` | Download and install a new version. |

The objects of a new frame are grouped, so clicking one selects them all, including hidden parts. Only the plug-in remembers this: nothing is saved in the drawing. The grouping stays after the frame is deleted, until you close the drawing. Use `DRAWINGCLIPUNGROUP` to remove it, or Ctrl+Shift+A to turn group selection on or off.

AutoCAD's undo and redo also work on section frames. Frames exist only in memory: a reopened drawing shows everything. Plots also show the cropped view, so remove the frames before plotting.
