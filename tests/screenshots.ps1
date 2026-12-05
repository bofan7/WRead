# Regenerates the Windows screenshots used in README.md (docs/images/windows-*.png) from WRead.exe.
# Run after build.ps1:  powershell -STA -File tests\screenshots.ps1
param([string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'docs\images'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml
$root = Split-Path $PSScriptRoot
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'WRead.exe'))
New-Item -Type Directory $Out -Force | Out-Null
# Public Documents, so the folder shown in the converter does not carry the user's name.
$dir = Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'WRead 示例'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
New-Item -Type Directory $dir | Out-Null
$utf8 = New-Object Text.UTF8Encoding $false

# Two demo books built from the sample book's own text, so no outside text is needed.
$sample = [WRead.Book]::Sample()
$notes = New-Object Text.StringBuilder
$chapter = 1
foreach ($p in $sample.Pages) {
    [void]$notes.Append("第" + "一二三四"[$chapter - 1] + "章 " + $p.Heading + "`n")
    for ($k = 0; $k -lt 3; $k++) { [void]$notes.Append($p.Body + "`n`n") }
    $chapter++
}
[IO.File]::WriteAllText((Join-Path $dir '草木观察手记.txt'), $notes.ToString(), $utf8)
$walk = "Chapter 1 Morning`n" + ("The street was quiet before the shops opened, and the ginkgo leaves lay in a bright line along the kerb. " * 12) + "`n`nChapter 2 Rain`n" + ("By noon the rain had started, and every window held a small grey copy of the sky. " * 12)
[IO.File]::WriteAllText((Join-Path $dir 'City Walks.txt'), $walk, $utf8)

[System.Threading.SynchronizationContext]::SetSynchronizationContext((New-Object System.Windows.Threading.DispatcherSynchronizationContext))
function Pump($ms) {
    $end = [DateTime]::Now.AddMilliseconds($ms)
    while ([DateTime]::Now -lt $end) {
        $f = New-Object System.Windows.Threading.DispatcherFrame
        [void][System.Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke([System.Windows.Threading.DispatcherPriority]::Background, [Action]{ $f.Continue = $false })
        [System.Windows.Threading.Dispatcher]::PushFrame($f); Start-Sleep -Milliseconds 10
    }
}
function Shot($r, $name) {
    $visual = [System.Windows.Media.VisualTreeHelper]::GetChild($r.Window, 0)
    $b = New-Object System.Windows.Media.Imaging.RenderTargetBitmap ([int]$visual.ActualWidth), ([int]$visual.ActualHeight), 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($visual)
    $png = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $png.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create([System.Windows.Media.Imaging.BitmapSource]$b))
    $fs = [IO.File]::Create((Join-Path $Out "$name.png")); $png.Save($fs); $fs.Close()
    "saved $name.png"
}
function Click($button) { $button.RaiseEvent((New-Object System.Windows.RoutedEventArgs ([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent), $button)) }

$prefs = [WRead.Preferences]::Read((Join-Path $dir 'settings'))
$r = New-Object WRead.Reader $prefs
$r.Window.Width = 1320; $r.Window.Height = 820; $r.Window.Show()
$t = $r.Open([string[]]@((Join-Path $dir '草木观察手记.txt'), (Join-Path $dir 'City Walks.txt'))); while (-not $t.IsCompleted) { Pump 50 }
# The sample book, with its drawing, as a third tab.
$open = [WRead.Reader].GetMethod('OpenTab', [Reflection.BindingFlags]'NonPublic,Instance')
[void]$open.Invoke($r, @($sample, $true)); Pump 600
Shot $r 'windows-day'
$r.ActivateTab(0); Pump 300; $r.Go(1); Pump 300
$r.OpenSearch(); $r.Window.FindName('SearchBox').Text = '叶柄'; Pump 900
Shot $r 'windows-search'
$r.CloseSearch(); Pump 200
$r.Timer.SinceBreak = [WRead.Reader]::RestEvery; $r.ShowRest(); Pump 700
Shot $r 'windows-rest'
$r.CloseRest($true); Pump 400
Click $r.Window.FindName('Themes').Children[2]; Pump 500
Shot $r 'windows-night'
Click $r.Window.FindName('Themes').Children[0]; Pump 300
$r.ActivateTab(1); Pump 300; $r.SetLanguage($true); Pump 500
Shot $r 'windows-english'
$r.SetLanguage($false); Pump 200
# The format converter on a longer book, with EasyPub's simple chapter rule chosen.
$novel = New-Object Text.StringBuilder
$names = '秋天的折扇', '一阵清风', '竹影穿过窗台', '雨后的石阶', '银杏树下', '香樟的气味', '叶脉的走向', '苔藓的颜色', '窗边的竹子', '傍晚的风', '落叶', '回家'
for ($k = 0; $k -lt $names.Count; $k++) {
    [void]$novel.Append('第' + [WRead.Chapters]::HanNumber($k + 1) + '章 ' + $names[$k] + "`n")
    foreach ($p in $sample.Pages) { [void]$novel.Append($p.Body + "`n`n") }
}
$long = Join-Path $dir '《草木手记》作者：林间.txt'
[IO.File]::WriteAllText($long, $novel.ToString(), $utf8)
$r.OpenConverter($long); Pump 1500
Click $r.Window.FindName('RuleModes').Children[1]; Pump 900
Shot $r 'windows-convert'
$r.CloseConverter(); Pump 200
# Markdown with formulas, a list, a table and code.
$md = @'
# 第一章 笔记

勾股定理：直角三角形两条直角边的平方和等于斜边的平方，即 $a^2 + b^2 = c^2$。一元二次方程的**求根公式**是

$$x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}$$

$$\sum_{n=1}^{\infty} \frac{1}{n^2} = \frac{\pi^2}{6} \tag{2}$$

1. 先画图
2. 再列方程
   - 注意单位
3. 最后验算

| 叶形 | 例子 |
| --- | --- |
| 扇形 | 银杏 |
| 卵形 | 香樟 |

> 观察是一切知识的开始。
'@
$mdPath = Join-Path $dir '学习笔记.md'
[IO.File]::WriteAllText($mdPath, $md, $utf8)
$t = $r.Open([string[]]@($mdPath)); while (-not $t.IsCompleted) { Pump 50 }
Pump 900
Shot $r 'windows-markdown'
$r.Window.Close()
Remove-Item $dir -Recurse -Force
