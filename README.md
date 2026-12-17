<p align="center"><img src="mac/AppIcon.png" width="128" alt="WRead"></p>

<h1 align="center">WRead</h1>

<p align="center">
  安静、好看的电子书与文档阅读器，自带格式转换 · A calm, good-looking reader for books and documents, with a format converter<br>
  PDF · EPUB · MOBI · TXT · Word · Markdown · LaTeX · HTML · RTF · FB2 · ODT<br>
  Windows · macOS
</p>

<p align="center">
  <a href="#中文">中文</a> ·
  <a href="#english">English</a> ·
  <a href="https://github.com/bofan7/WRead/releases/latest">下载 Download</a>
</p>

![WRead](docs/images/windows-day.png)

| 格式转换 · Converter | Markdown / LaTeX 公式 · Formulas |
|---|---|
| ![格式转换](docs/images/windows-convert.png) | ![Markdown](docs/images/windows-markdown.png) |
| **搜索 · Search** | **护眼提醒 · Eye-rest reminder** |
| ![搜索](docs/images/windows-search.png) | ![护眼提醒](docs/images/windows-rest.png) |
| **夜间主题 · Night theme** | **English interface** |
| ![夜间](docs/images/windows-night.png) | ![English](docs/images/windows-english.png) |

<p align="center"><b>macOS</b></p>

| 阅读 · Reading | 护眼提醒 · Eye-rest reminder | English · 夜间 Night |
|---|---|---|
| ![macOS](docs/images/macos-reading.png) | ![macOS 护眼提醒](docs/images/macos-rest.png) | ![macOS English](docs/images/macos-english.png) |

---

## 中文

### 下载

| 系统 | 下载 | 说明 |
|---|---|---|
| Windows 10 / 11 | [WRead-Windows.exe](https://github.com/bofan7/WRead/releases/latest/download/WRead-Windows.exe) | 单个 exe，约 140 MB，自带运行库和三款正文字体，下载后双击即可，无需安装。仓库根目录的 `WRead.exe`（约 680 KB）是旧版，不再更新。 |
| macOS（Apple 芯片 M1–M4） | [WRead-macOS-arm64.dmg](https://github.com/bofan7/WRead/releases/latest/download/WRead-macOS-arm64.dmg) | macOS 12 或更新版本 |
| macOS（Intel 芯片） | [WRead-macOS-x64.dmg](https://github.com/bofan7/WRead/releases/latest/download/WRead-macOS-x64.dmg) | macOS 12 或更新版本 |

不知道 Mac 是哪种芯片：点左上角苹果菜单 →“关于本机”，“芯片”一栏写着 Apple M 系列就选 arm64，写着 Intel 就选 x64。

**macOS 第一次打开**：WRead 没有经过 Apple 公证，第一次打开会被系统拦下。

1. 打开 `.dmg`，把 WRead 拖进“应用程序”。
2. 在“应用程序”里右键点 WRead，选“打开”，再点“打开”。
3. 如果还是打不开：打开“系统设置 → 隐私与安全性”，往下找到 WRead，点“仍要打开”。

之后就可以像普通应用一样打开了。

### 功能

- **常见格式都能打开**：
  - 电子书：PDF、EPUB（含插图）、MOBI / AZW / AZW3（无 DRM）、FB2。
  - 文档：Word（.docx）、ODT、RTF、HTML。旧版 .doc 请先另存为 .docx。
  - Markdown 和 LaTeX 自动排版：标题、列表、表格、引用、代码、图片、脚注，`$…$` 和 `$$…$$` 公式像排版好的论文一样显示，LaTeX 的章节编号、编号公式、定理、交叉引用和参考文献也会处理。
  - TXT 和其他纯文本（字幕、日志、代码等）。TXT 自动识别 UTF-8 / GBK 编码和章节标题，支持“第一章”“第十二回”“卷三”“序章”“番外”“Chapter 1”等几十种写法。
- **格式转换**：吸收了 EasyPub 的章节切分方式，把以上任意格式的书转成 EPUB、TXT 或 PDF。
  - 章节规则：自动识别；简易规则（“第 / 卷” + 汉字或阿拉伯数字 + “章 / 回 / 卷 / 节 / 集 / 部”，可附加“序言、后记”等规则）；正则表达式（带 EasyPub 的预设）；按长度均分。
  - 右侧实时预览章节，可以逐章改名、并入上一章，或自动合并过短的章节。
  - 从“《书名》作者：某某.txt”这类文件名识别书名和作者。
  - 转 EPUB 时保留排版、图片和公式，可以用书名生成封面或选一张图片。
  - 转 PDF 时嵌入宋体、黑体或楷体（只含用到的字），文字可以搜索、复制，带目录书签和页码。
  - 带文字层的 PDF 也能转成 TXT 或 EPUB，会自动去掉页眉页码、把断行接成段落；扫描版 PDF 不行。
- **多标签**：每本书一个标签，像 IDE 一样在顶部切换；关闭程序后下次打开会恢复。
- **目录与书签**：左侧显示章节目录（PDF 显示页码），可以给任意一页加书签。
- **全文搜索**：除 PDF 外的所有格式都能全文搜索。结果按章节列出所在的句子，点击结果才跳转，所有结果高亮。
- **三种布局**：连续滚动、单页、双页；缩放 25%–400%，或自动适合页宽、整页。
- **阅读主题**：日间、暖纸、夜间，可自定义背景色和文字色，PDF 也会跟着变色，夜间插图会调暗。窗口标题栏随主题变色，夜间不再有一条刺眼的白边（Windows 11 精确取色，Windows 10 和 macOS 夜间变为深色）。
- **字体**：宋体、黑体、楷体，可调字号和行距。macOS 自带的楷体（Kaiti SC）需要先在“字体册”里下载，没下载时用宋体代替。
- **复制文字**：选中正文复制，Windows 版可以跨页拖动选择。
- **今日阅读时间**：只在打开了书、窗口在前台时计时，每天凌晨 2 点重新计算，可关闭。
- **护眼提醒**：每连续阅读 30 分钟，提醒你看向远处 20 秒，带倒计时，可关闭。
- **中文 / English**：右上角的 `EN` / `中` 按钮切换界面语言，默认中文。
- **记住进度**：每本书记住读到的位置。
- **轻量**：Windows 版是一个约 680 KB 的 exe，不需要安装，不带任何第三方库。图片看到时才读取，闲置时不占用 CPU。

Windows 版可在阅读设置中调整正文宽度和段落间距，勾选「本书独立排版」单独保存字体、字号、行距、段距、宽度、布局和缩放。F11 进入沉浸阅读，将鼠标移到屏幕上沿或下沿可唤出工具栏。

macOS 版支持标题、粗体、斜体、引用和代码等基础样式。打开文档后点击「格式转换」，选择 EPUB、TXT 或 PDF 并指定保存位置。完整图文排版、公式渲染和章节编辑目前由 Windows 版提供。

### 怎么用

- **打开书**：点右上角“打开文件”（可多选），或者把文件拖进窗口。Windows 上还可以在资源管理器里复制文件，回到 WRead 按 Ctrl+V；macOS 上可以在访达里右键 →“打开方式”→ WRead。
- **翻页**：滚动鼠标或触控板；底部工具栏可以翻页、输入页码、缩放和加书签。
- **目录**：点左侧章节跳转；切到“书签”查看加过书签的页。
- **搜索**：按 Ctrl+F（macOS 为 ⌘F），输入要找的词，搜索框下方按章节列出所有结果，阅读位置不变；点击结果（或按 ↓ 选择后按 Enter）跳到该处。F3 / Shift+F3（macOS 为 ⌘G / ⌘⇧G）下一个、上一个。
- **阅读设置**：点右上角“阅读设置”，调整主题、布局、字体、字号、行距，以及计时和护眼提醒的开关。
- **格式转换**（Windows）：点右上角“格式转换”，正在读的书会自动放进来，也可以把文件拖到右侧。选章节规则，在右侧检查章节、改名或合并，选输出格式后点“转换为 …”。默认保存在源文件旁边；勾选“完成后在 WRead 中打开”会直接打开转好的书。按 Esc 关闭。

#### 快捷键

| 操作 | Windows | macOS |
|---|---|---|
| 打开文件 | Ctrl+O | ⌘O |
| 返回 / 前进（目录、页码、搜索跳转） | Alt+← / Alt+→ | — |
| 书签备注和摘录 | Ctrl+Shift+D 或右键星标 | — |
| 本地书架 | Ctrl+L | — |
| 自动滚动（连续布局） | F8 | — |
| 切换标签 | Ctrl+Tab / Ctrl+Shift+Tab | ⌃Tab / ⌃⇧Tab |
| 关闭标签 | Ctrl+W、鼠标中键 | ⌘W、鼠标中键 |
| 搜索 | Ctrl+F，F3 / Shift+F3 | ⌘F，⌘G / ⌘⇧G |
| 加书签 | Ctrl+D | ⌘D |
| 上一页 / 下一页 | ← / →，PageUp / PageDown | ← / → |
| 缩放 | Ctrl+滚轮、Ctrl+加减号，Ctrl+0 自动 | ⌘+ / ⌘−，⌘0 自动 |
| 全屏 | F11，Esc 退出 | ⌃⌘F，Esc 退出 |

### 隐私

WRead 不联网，不收集任何数据。文档里的网络图片不会下载，只有你点击网页链接时才会在浏览器里打开。阅读进度和设置只保存在本机：Windows 在 `%LocalAppData%\WRead\reader.xml`，macOS 在 `~/Library/Application Support/WRead/reader.xml`。

### 从源码构建

- **Windows**：需要 .NET 8 SDK。Windows 版和 macOS 版是同一个程序，代码在 `mac/`。`fonts/` 里的字体会打进 exe。
  ```powershell
  .\mac\publish-windows.ps1            # 生成 publish\win-x64\WRead.exe
  ```
- **旧版 Windows（WPF）**：只需要 Windows 自带的 .NET Framework 4.x，`src/` 的共用代码也靠它的测试检查。
  ```powershell
  .\build.ps1                          # 生成旧版 WRead.exe
  .\tests\check.ps1                    # 运行自动化测试
  powershell -STA -File tests\screenshots.ps1   # 重新生成 README 截图
  ```
- **macOS**：需要 .NET 8 SDK。macOS 版在 `mac/`，界面用 Avalonia，PDF 用 PDFium；读书、各种格式的解析、章节识别、转换、计时和界面文字和 Windows 版共用 `src/` 里的代码。
  ```bash
  dotnet publish mac/WRead.Mac.csproj -c Release -r osx-arm64 --self-contained true -o publish
  bash mac/package.sh osx-arm64 publish          # 生成 dist/WRead.app 和 dmg
  dist/WRead.app/Contents/MacOS/WRead --self-test selftest   # 自检并保存截图
  ```
- 每次推送，GitHub Actions 都会构建 Windows exe，并在 Apple 芯片和 Intel 两种 Mac 上构建并自检；推送 `v*` 标签时自动发布 Release，包含 Windows exe 和两个 dmg。

### 许可证

[MIT](LICENSE)：可以自由使用、修改和分发，包括商用，只需保留版权声明。

---

## English

### Download

| System | Download | Notes |
|---|---|---|
| Windows 10 / 11 | [WRead-Windows.exe](https://github.com/bofan7/WRead/releases/latest/download/WRead-Windows.exe) | One exe of about 140 MB, with the runtime and the three body fonts inside; download and double-click, nothing to install. The `WRead.exe` (about 680 KB) in the repository root is the old version and is no longer updated. |
| macOS (Apple silicon, M1–M4) | [WRead-macOS-arm64.dmg](https://github.com/bofan7/WRead/releases/latest/download/WRead-macOS-arm64.dmg) | macOS 12 or later |
| macOS (Intel) | [WRead-macOS-x64.dmg](https://github.com/bofan7/WRead/releases/latest/download/WRead-macOS-x64.dmg) | macOS 12 or later |

Not sure which Mac you have? Open the Apple menu → About This Mac. If "Chip" says Apple M-something, take arm64; if it says Intel, take x64.

**First launch on macOS**: WRead is not notarised by Apple, so macOS blocks it the first time.

1. Open the `.dmg` and drag WRead to Applications.
2. In Applications, right-click WRead, choose Open, then Open again.
3. If it is still blocked, open System Settings → Privacy & Security, scroll down to WRead and click Open Anyway.

After that it opens like any other app.

### Features

- **Opens the usual formats**:
  - E-books: PDF, EPUB (with pictures), MOBI / AZW / AZW3 (without DRM) and FB2.
  - Documents: Word (.docx), ODT, RTF and HTML. Save old .doc files as .docx first.
  - Markdown and LaTeX are typeset: headings, lists, tables, quotes, code, pictures and footnotes, with `$…$` and `$$…$$` formulas drawn as in a typeset paper. For LaTeX, section numbers, numbered equations, theorems, cross-references and the bibliography are handled too.
  - TXT and other plain text (subtitles, logs, code and so on). TXT files are read as UTF-8 or GBK automatically, and chapter headings are found in dozens of styles, from 第一章 and 卷三 to Chapter 1 and Prologue.
- **Format converter**: turns a book in any of these formats into EPUB, TXT or PDF, with EasyPub's ways of finding chapters.
  - Chapter rules: automatic; a simple rule (第 / 卷, Chinese or Arabic numbers, then 章 / 回 / 卷 / 节 / 集 / 部, plus an extra rule for sections such as a preface or afterword); a regular expression (with EasyPub's presets); or equal parts.
  - A live chapter preview where each chapter can be renamed or merged into the one before, and short chapters can be merged automatically.
  - Title and author are taken from download names such as 《书名》作者：某某.txt.
  - EPUB output keeps formatting, pictures and formulas, with a cover drawn from the title or a picture of your choice.
  - PDF output embeds a Song, Hei or Kai font (only the characters used); its text can be searched and copied, and it has an outline and page numbers.
  - PDFs with a text layer can be turned into TXT or EPUB: running headers and page numbers are dropped and broken lines are joined into paragraphs. Scanned PDFs cannot be converted.
- **Tabs**: one tab per book, switched along the top like an IDE, and reopened next time.
- **Contents and bookmarks**: chapters on the left (page numbers for PDF), and a bookmark on any page.
- **Search**: full-text search in every format except PDF. Matches are listed by chapter with their sentence, and the reader only moves when you click one. Every match is highlighted.
- **Three layouts**: continuous scrolling, single page, two-page spread; zoom from 25% to 400%, or fit width or the whole page.
- **Themes**: day, sepia and night, with your own paper and text colours. PDF pages are recoloured too, and pictures are dimmed at night. The window's title bar takes the theme's colour, so there is no bright white strip above the page at night (exact colours on Windows 11; a dark title bar at night on Windows 10 and macOS).
- **Fonts**: serif (Song), sans (Hei) and Kai, with adjustable size and line spacing. On macOS, Kaiti SC has to be downloaded in Font Book first; until then Song is used.
- **Copy text**: select and copy; on Windows a selection can run across pages.
- **Reading time today**: counted only while a book is open and the window is in front, starting again at 2:00 each day. It can be turned off.
- **Eye-rest reminder**: after 30 minutes of reading, a reminder to look into the distance for 20 seconds, with a countdown. It can be turned off.
- **中文 / English**: the `EN` / `中` button at the top right switches the interface language. Chinese is the default.
- **Reading position**: each book remembers where you were.
- **Light**: the Windows app is a single exe of about 680 KB, with nothing to install and no third-party libraries. Pictures are read only when they are shown, and the app uses no CPU while idle.

On Windows, adjust text width and paragraph spacing in Reading settings. Enable “Layout for this book” to save typography, layout and zoom separately. In full screen, move the pointer to the top or bottom edge to reveal the controls.

On macOS, headings, bold, italic, quotes and code have basic formatting. Open a document and choose Convert to save an EPUB, TXT or PDF. Full image layout, formula rendering and chapter editing are available on Windows.

### How to use

- **Open books**: click Open at the top right (you can pick several), or drop files on the window. On Windows you can also copy files in Explorer and press Ctrl+V in WRead; on macOS, right-click a file in Finder → Open With → WRead.
- **Turn pages**: scroll with the mouse or trackpad; the toolbar at the bottom turns pages, takes a page number, zooms and adds bookmarks.
- **Contents**: click a chapter on the left to jump to it; switch to Bookmarks to see your bookmarked pages.
- **Search**: press Ctrl+F (⌘F on macOS) and type a word. Every match is listed by chapter under the box while your reading position stays put. Click a result (or press ↓, then Enter) to go there. F3 / Shift+F3 (⌘G / ⌘⇧G on macOS) go to the next and previous match.
- **Settings**: click Settings at the top right for theme, layout, font, text size and line spacing, and to turn reading time and the eye-rest reminder on or off.
- **Convert** (Windows): click Convert at the top right. The book you are reading is put in, or you can drop a file on the right. Choose a chapter rule, check the chapters on the right (rename or merge them), choose the output format and click Convert to …. Books are saved next to the source file by default; with "Open in WRead when done" ticked, the new book opens straight away. Esc closes the converter.

#### Keyboard shortcuts

| Action | Windows | macOS |
|---|---|---|
| Open files | Ctrl+O | ⌘O |
| Back / forward after a jump | Alt+← / Alt+→ | — |
| Bookmark note and excerpt | Ctrl+Shift+D or right-click the star | — |
| Local library | Ctrl+L | — |
| Auto-scroll in continuous layout | F8 | — |
| Switch tabs | Ctrl+Tab / Ctrl+Shift+Tab | ⌃Tab / ⌃⇧Tab |
| Close tab | Ctrl+W, middle click | ⌘W, middle click |
| Search | Ctrl+F, F3 / Shift+F3 | ⌘F, ⌘G / ⌘⇧G |
| Bookmark | Ctrl+D | ⌘D |
| Previous / next page | ← / →, Page Up / Page Down | ← / → |
| Zoom | Ctrl+wheel, Ctrl+plus/minus, Ctrl+0 for automatic | ⌘+ / ⌘−, ⌘0 for automatic |
| Full screen | F11, Esc to leave | ⌃⌘F, Esc to leave |

### Privacy

WRead never goes online and collects nothing. Pictures on the web are not downloaded, and a web link opens in your browser only when you click it. Reading positions and settings stay on your computer: `%LocalAppData%\WRead\reader.xml` on Windows, `~/Library/Application Support/WRead/reader.xml` on macOS.

### Building from source

- **Windows**: the .NET 8 SDK. The Windows and macOS apps are the same program, in `mac/`; the fonts in `fonts/` are built into the exe.
  ```powershell
  .\mac\publish-windows.ps1            # builds publish\win-x64\WRead.exe
  ```
- **Old Windows app (WPF)**: only the .NET Framework 4.x that comes with Windows; its tests also check the shared code in `src/`.
  ```powershell
  .\build.ps1                          # builds the old WRead.exe
  .\tests\check.ps1                    # runs the automated tests
  powershell -STA -File tests\screenshots.ps1   # redraws the README screenshots
  ```
- **macOS**: the .NET 8 SDK. The macOS app is in `mac/`, with an Avalonia interface and PDFium for PDF pages; book reading, the format readers, chapter detection, conversion, the timer and the interface text are shared with the Windows app in `src/`.
  ```bash
  dotnet publish mac/WRead.Mac.csproj -c Release -r osx-arm64 --self-contained true -o publish
  bash mac/package.sh osx-arm64 publish          # builds dist/WRead.app and the dmg
  dist/WRead.app/Contents/MacOS/WRead --self-test selftest   # checks the app and saves screenshots
  ```
- On every push, GitHub Actions builds the Windows exe and builds and self-tests the app on both Apple silicon and Intel Macs; pushing a `v*` tag publishes a release with the Windows exe and both disk images.

### License

[MIT](LICENSE): free to use, change and share, including commercially, as long as the copyright notice is kept.
