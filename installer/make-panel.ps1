# make-panel.ps1
# Draws the installer artwork in the style of a mid-nineties setup wizard:
#   panel.bmp   picture on the left of every page: a PC, a telephone line over two poles
#               and an MQTT broker. The two telephones are painted by the installer at the
#               positions PHONE1 / PHONE2 in installer.nsi.
#   phone.ico   telephone used where Windows does not have its own one.

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$w = 122; $h = 227
$bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [Drawing.Graphics]::FromImage($bmp)

function Color([string]$c) { [Drawing.ColorTranslator]::FromHtml($c) }
function Poly([string]$fill, [string]$edge, [double[]]$p) {
    $pts = New-Object 'Drawing.Point[]' ($p.Length / 2)
    for ($i = 0; $i -lt $pts.Length; $i++) {
        $pts[$i] = New-Object Drawing.Point ([int][Math]::Round($p[2 * $i])), ([int][Math]::Round($p[2 * $i + 1]))
    }
    $b = New-Object Drawing.SolidBrush (Color $fill); $g.FillPolygon($b, $pts); $b.Dispose()
    if ($edge) { $e = New-Object Drawing.Pen (Color $edge); $g.DrawPolygon($e, $pts); $e.Dispose() }
}
function Line([string]$c, $x1, $y1, $x2, $y2, $width = 1) {
    $p = New-Object Drawing.Pen (Color $c), $width; $g.DrawLine($p, $x1, $y1, $x2, $y2); $p.Dispose()
}
function Wire([string]$c, [int[]]$p, $width = 1) {
    $pen = New-Object Drawing.Pen (Color $c), $width
    $g.DrawBezier($pen, $p[0], $p[1], $p[2], $p[3], $p[4], $p[5], $p[6], $p[7]); $pen.Dispose()
}

# Boxes stand on a 2:1 grid: u runs right-down, v runs left-down, z up.
$script:ox = 0; $script:oy = 0
function P($u, $v, $z) { ($script:ox + ($u - $v)), ($script:oy + ($u + $v) / 2 - $z) }
function Quad([string]$fill, [string]$edge, $a, $b, $c, $d) {
    Poly $fill $edge ((P @a) + (P @b) + (P @c) + (P @d))
}
# Box from (u0,v0,z0) with size (du,dv,dz): top, the left face and the right face are visible.
function Box($u0, $v0, $z0, $du, $dv, $dz, $top = "#E0E0E0", $left = "#C0C0C0", $right = "#808080") {
    $u1 = $u0 + $du; $v1 = $v0 + $dv; $z1 = $z0 + $dz
    Quad $top   "#000000" @($u0,$v0,$z1) @($u1,$v0,$z1) @($u1,$v1,$z1) @($u0,$v1,$z1)
    Quad $left  "#000000" @($u0,$v1,$z0) @($u1,$v1,$z0) @($u1,$v1,$z1) @($u0,$v1,$z1)
    Quad $right "#000000" @($u1,$v0,$z0) @($u1,$v1,$z0) @($u1,$v1,$z1) @($u1,$v0,$z1)
}
# Rectangle on the left face v = $v of a box.
function OnLeft([string]$fill, [string]$edge, $v, $u0, $z0, $du, $dz) {
    Quad $fill $edge @($u0,$v,$z0) @(($u0+$du),$v,$z0) @(($u0+$du),$v,($z0+$dz)) @($u0,$v,($z0+$dz))
}
function OnRight([string]$fill, [string]$edge, $u, $v0, $z0, $dv, $dz) {
    Quad $fill $edge @($u,$v0,$z0) @($u,($v0+$dv),$z0) @($u,($v0+$dv),($z0+$dz)) @($u,$v0,($z0+$dz))
}

$g.Clear((Color "#008080"))

# --- telephone line, behind everything else
Wire "#000080" @(68, 55, 74, 63, 78, 64, 84, 66) 2
Wire "#0000FF" @(99, 84, 104, 92, 98, 94, 93, 99)
Wire "#0000FF" @(80, 97, 66, 112, 52, 117, 38, 122)
Wire "#0000FF" @(92, 102, 78, 117, 64, 123, 50, 128)
Wire "#0000FF" @(44, 126, 50, 146, 36, 146, 31, 160)
Wire "#000080" @(40, 186, 48, 196, 54, 194, 64, 196) 2

# --- poles with cross arm and insulators
foreach ($pole in @(86, 92, 40), @(44, 117, 42)) {
    $x = $pole[0]; $y = $pole[1]; $len = $pole[2]
    Poly "#808000" "#000000" @(($x-1), $y, ($x+2), $y, ($x+2), ($y+$len), ($x-1), ($y+$len))
    Poly "#808000" "#000000" @(($x-8), ($y+4), ($x+8), ($y+10), ($x+8), ($y+13), ($x-8), ($y+7))
    foreach ($i in -6, 6) {
        $yy = $y + 5 + [int]($i * 0.375)
        Poly "#FFFFFF" "#000000" @(($x+$i-1), ($yy-2), ($x+$i+1), ($yy-2), ($x+$i+1), ($yy+1), ($x+$i-1), ($yy+1))
    }
}

# --- the PC that runs VRChat: case, monitor, keyboard
$script:ox = 41; $script:oy = 38
Box 0 0 0 30 26 9
OnLeft "#808080" "#000000" 26 17 4 10 2
OnLeft "#00FF00" $null 26 3 3 2 1
Box 6 4 9 18 16 2
Box 2 1 11 25 21 22
OnLeft "#808080" "#000000" 22 4 13 21 18
OnLeft "#00FFFF" "#000080" 22 6 15 17 14
OnLeft "#000080" $null 22 8 24 9 3
OnLeft "#FFFFFF" $null 22 8 18 9 6
OnLeft "#000080" $null 22 14 18 6 3
Box 3 34 0 26 9 2 "#C0C0C0" "#808080" "#808080"
for ($i = 0; $i -lt 3; $i++) {
    $a = P 5 (36 + 2 * $i) 2; $b = P 27 (36 + 2 * $i) 2
    Line "#808080" $a[0] $a[1] $b[0] $b[1]
}

# --- the broker: a tower with drive bays
$script:ox = 88; $script:oy = 188
Box 0 0 0 20 24 44
OnLeft "#808080" "#000000" 24 3 36 14 6
OnLeft "#808080" "#000000" 24 3 28 14 6
OnLeft "#000080" "#000000" 24 3 18 14 7
OnLeft "#00FF00" $null 24 5 20 2 2
OnLeft "#FFFF00" $null 24 9 20 2 2
for ($i = 0; $i -lt 5; $i++) {
    $a = P 4 24 (4 + 2.5 * $i); $b = P 16 24 (4 + 2.5 * $i)
    Line "#808080" $a[0] $a[1] $b[0] $b[1]
}

# --- sunken edge
Line "#808080" 0 0 ($w - 1) 0; Line "#808080" 0 0 0 ($h - 1)
Line "#FFFFFF" 0 ($h - 1) ($w - 1) ($h - 1); Line "#FFFFFF" ($w - 1) 0 ($w - 1) ($h - 1)

$g.Dispose()
$bmp.Save((Join-Path $PSScriptRoot "panel.bmp"), [Drawing.Imaging.ImageFormat]::Bmp)
$bmp.Dispose()

# --- phone.ico: 32x32, 32 bit
$bmp = New-Object Drawing.Bitmap 32, 32, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [Drawing.Graphics]::FromImage($bmp)
Poly "#808000" "#000000" @(3, 23, 17, 29, 28, 20, 28, 24, 17, 31, 3, 26)
Poly "#FFFF00" "#000000" @(3, 22, 10, 11, 22, 11, 28, 20, 17, 28)
Poly "#FFFFFF" "#000000" @(10, 21, 14, 15, 20, 17, 17, 24)
Line "#808080" 13 19 17 21; Line "#808080" 14 17 18 19
Poly "#FFFF00" "#000000" @(2, 9, 6, 4, 23, 3, 29, 8, 28, 13, 23, 12, 21, 8, 10, 9, 8, 13, 3, 14)
Line "#FFFFFF" 7 6 22 5
$g.Dispose()

$xor = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter $xor
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]1)
$writer.Write([byte]32); $writer.Write([byte]32); $writer.Write([uint16]0)
$writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32](40 + 4096 + 128)); $writer.Write([uint32]22)
$writer.Write([uint32]40); $writer.Write([int]32); $writer.Write([int]64); $writer.Write([uint16]1); $writer.Write([uint16]32)
1..6 | ForEach-Object { $writer.Write([uint32]0) }
for ($y = 31; $y -ge 0; $y--) { for ($x = 0; $x -lt 32; $x++) { $writer.Write([int]$bmp.GetPixel($x, $y).ToArgb()) } }
$writer.Write((New-Object byte[] 128))
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot "phone.ico"), $xor.ToArray())
$bmp.Dispose()
