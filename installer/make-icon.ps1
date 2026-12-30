# make-icon.ps1
# Draws Assets\mqtt_icon.ico: a purple MQTT card with a MIDI keyboard and its plug in front, in the
# 16 colors of Windows 95. The keyboard and the plug are cut from the MIDI icon of the Windows 95
# multimedia settings (mmsys.cpl), which is Microsoft's artwork.
#
# 16, 24, 32 and 48 pixels have a drawing of their own. The larger sizes are whole multiples of
# them, so every pixel stays a sharp square.

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

# '.' is transparent
$palette = @{
    '#' = 0x000000; 'd' = 0x808080; 'l' = 0xC0C0C0; 'W' = 0xFFFFFF
    'p' = 0x800080; 'm' = 0xFF00FF; 'o' = 0x808000; 'Y' = 0xFFFF00
}

$drawings = @{}

$drawings[16] = @'
.############...
#mmmmmmmmmmmp#..
#mppWWWWppppd#..
#mppppppWpppd#..
#mppWWWppWppd#..
#mpppppWpWppd#..
#mppWWpWpWppd#..
#mppWWpWpWppd#..
#mppppd#pd#pd#..
#mpppdd#dd#dd#d#
#pdddd##l##l##l#
.###dl#Wl#Wl#Wd#
...dWWWWWWWWWd##
oo.#d#d#d#d#d##.
Yoo###########..
###.............
'@

$drawings[24] = @'
.######################.
#mmmmmmmmmmmmmmmmmmmmmp#
#mppppppppppppppppppppd#
#mpWpppWppWWppWWWpWWWpd#
#mpWWpWWpWppWppWpppWppd#
#mpWpWpWpWppWppWpppWppd#
#mpWpppWpWppWppWpppWppd#
#mpWpppWppWWpppWpppWppd#
#mppppppppppWWppppppppd#
#mppppppppppppppppppppd#
#mppppppppppppppppppppd#
#mppppppppppp##dpp##dpd#
#mppppppppdd##ddd##dddd#
#mpppppppdW##ddWl##ddWW#
#mppppppdW##ddWl##ddWWW#
#pddddddWWdddWlWdddWWWd#
.#####dWWlWWWlWWWlWWWdd#
.....dWWlWWWlWWWlWWWdd#.
....#ddd#ddd#ddd#dddd#..
.ooo#ddd#ddd#ddd#ddd#...
oYYo################....
oYlo#llllld#............
oooo#######.............
.###....................
'@

$drawings[32] = @'
.#############################..
#mmmmmmmmmmmmmmmmmmmmmmmmmmmmp#.
#mpppppppppppppppppppppppppppd#.
#mpppppppppppppppppppppppppppd#.
#mpWWWWpppWpppWppWWppWWWpWWWpd#.
#mpppppWppWWpWWpWppWppWpppWppd#.
#mpWWWppWpWpWpWpWppWppWpppWppd#.
#mppppWpWpWpppWpWppWppWpppWppd#.
#mpWWpWpWpWpppWppWWpppWpppWppd#.
#mpWWpWpWppppppppppWWppppppppd#.
#mpppppppppppppppppppppppppppd#.
#mpppppppppppppppppppppppppppd#.
#mpppppppppppppppppppppppppppd#.
#mpppppppppppppppppppppppppppd#.
#mppppppppppp##dp##dpp##dp##dd#.
#mppppppppdd##dd##ddd##dd##dddd.
#mpppppppdW##dd##ddWl##dd##ddWW#
#mppppppdW##dd##ddWl##dd##ddWWW#
#mpppppdWWdddWdddWlWdddWdddWWWd#
#pdddddWWlWWWlWWWlWWWlWWWlWWWdd#
.####dWWlWWWlWWWlWWWlWWWlWWWdd#.
....#ddd#ddd#ddd#ddd#ddd#dddd#..
....#ddd#ddd#ddd#ddd#ddd#ddd#...
....########################....
.............od#................
.............od#................
.ooo.........od#................
oYYo#oooooooood#................
oYlo#llllllllld#................
oooo###########.................
.###............................
................................
'@

$drawings[48] = @'
.###########################################....
#mmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmmp#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpWWWWWpppppWWpppWWppWWWWppWWWWWWpWWWWWWppd#...
#mppppppWppppWWWpWWWpWWppWWpppWWpppppWWppppd#...
#mpWWWWppWpppWWWWWWWpWWppWWpppWWpppppWWppppd#...
#mpppppWppWppWWpWpWWpWWppWWpppWWpppppWWppppd#...
#mpWWpppWpWppWWpppWWpWWppWWpppWWpppppWWppppd#...
#mpWWWppWpWppWWpppWWpWWpWWWpppWWpppppWWppppd#...
#mpWWWWpWpWppWWpppWWppWWWWppppWWpppppWWppppd#...
#mpWWWWpWpWppppppppppppppWWppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mpppppppppppppppppppppppppppppppppppppppppd#...
#mppppppppppdddd##ddd##dddddddd##ddd##ddd##dddd#
#mpppppppppdWWW##dWW##dWWWlWWW##dWW##dWW##dWWWd#
#mppppppppdWWW##dWW##dWWWlWWW##dWW##dWW##dWWWdd#
#mpppppppdWWW##dWW##dWWWlWWW##dWW##dWW##dWWWddd#
#mppppppdWWW##dWW##dWWWlWWW##dWW##dWW##dWWWdddd#
#mpppppdWWW##dWW##dWWWlWWW##dWW##dWW##dWWWdddd#.
#mppppdWWW##dWW##dWWWlWWW##dWW##dWW##dWWWdddd#..
#pddddWWWdddWWdddWWWlWWWdddWWdddWWdddWWWdddd#...
.###dWWWWlWWWWlWWWWlWWWWlWWWWlWWWWlWWWWdddd#....
...dWWWWlWWWWlWWWWlWWWWlWWWWlWWWWlWWWWdddd#.....
..dWWWWlWWWWlWWWWlWWWWlWWWWlWWWWlWWWWdddd#......
.#dddd#dddd#dddd#dddd#dddd#dddd#dddddddd#.......
.#dddd#dddd#dddd#dddd#dddd#dddd#ddddddd#........
.#dddd#dddd#dddd#dddd#dddd#dddd#dddddd#.........
.#dddd#dddd#dddd#dddd#dddd#dddd#ddddd#..........
.####################################...........
.....................od#........................
.....................od#........................
.....................od#........................
.oooo................od#........................
oYYYYo...............od#........................
oYWYlo#oooooooooooooood#........................
oYYllo#lllllllllllllldd#........................
oYlllo#################.........................
.oooo##.........................................
..####..........................................
................................................
'@

# size of the image = drawing, factor
$images = @(@(16, 1), @(24, 1), @(32, 1), @(48, 1), @(32, 2), @(48, 2), @(32, 4), @(32, 8))

function Draw([int]$size, [int]$factor) {
    $rows = $drawings[$size] -split "\r?\n"
    if ($rows.Count -ne $size -or ($rows | Where-Object { $_.Length -ne $size })) { throw "The $size pixel drawing is not $size x $size." }
    $n = $size * $factor
    $bmp = New-Object Drawing.Bitmap $n, $n, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    for ($y = 0; $y -lt $n; $y++) {
        $row = $rows[[Math]::Floor($y / $factor)]
        for ($x = 0; $x -lt $n; $x++) {
            $c = [string]$row[[Math]::Floor($x / $factor)]
            if ($c -ne '.') { $bmp.SetPixel($x, $y, [Drawing.Color]::FromArgb(255, [Drawing.Color]::FromArgb($palette[$c]))) }
        }
    }
    $bmp
}

# Up to 48 pixels as a bitmap with a mask, above as PNG.
function Encode($bmp) {
    $s = New-Object IO.MemoryStream
    $n = $bmp.Width
    if ($n -gt 48) { $bmp.Save($s, [Drawing.Imaging.ImageFormat]::Png); return , $s.ToArray() }
    $w = New-Object IO.BinaryWriter $s
    $stride = [int]([Math]::Ceiling($n / 32) * 4)
    $w.Write([int]40); $w.Write([int]$n); $w.Write([int](2 * $n)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]($n * $n * 4 + $n * $stride)); 1..4 | ForEach-Object { $w.Write([int]0) }
    for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $w.Write([int]$bmp.GetPixel($x, $y).ToArgb()) } }
    for ($y = $n - 1; $y -ge 0; $y--) {
        $line = New-Object byte[] $stride
        for ($x = 0; $x -lt $n; $x++) {
            if ($bmp.GetPixel($x, $y).A -eq 0) { $i = $x -shr 3; $line[$i] = $line[$i] -bor (0x80 -shr ($x -band 7)) }
        }
        $w.Write($line)
    }
    , $s.ToArray()
}

$data = @(); $sizes = @()
foreach ($i in $images) {
    $bmp = Draw $i[0] $i[1]
    $sizes += $bmp.Width
    $data += , (Encode $bmp)
    $bmp.Dispose()
}

$ico = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $ico
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$data.Count)
$offset = 6 + 16 * $data.Count
for ($i = 0; $i -lt $data.Count; $i++) {
    $edge = [byte]($sizes[$i] -band 255)      # 0 stands for 256
    $w.Write($edge); $w.Write($edge); $w.Write([int16]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$data[$i].Length); $w.Write([int]$offset)
    $offset += $data[$i].Length
}
foreach ($d in $data) { $w.Write([byte[]]$d) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot "..\UdonMQTT-Bridge\Assets\mqtt_icon.ico"), $ico.ToArray())
