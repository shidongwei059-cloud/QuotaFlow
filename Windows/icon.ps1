# Windows icon drawn with the dimensions and curves in script/icon.swift.
param([Parameter(Mandatory)][string]$Path)
Add-Type -AssemblyName System.Drawing
$sizes = 16,24,32,48,64,128,256
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($Path))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $bitmap = [Drawing.Bitmap]::new($size,$size)
        $g = [Drawing.Graphics]::FromImage($bitmap)
        $g.SmoothingMode = 'AntiAlias'
        $g.ScaleTransform($size/1024.0,$size/1024.0)
        $base = [Drawing.Drawing2D.GraphicsPath]::new()
        $base.AddArc(83,83,398,398,180,90)
        $base.AddArc(543,83,398,398,270,90)
        $base.AddArc(543,543,398,398,0,90)
        $base.AddArc(83,543,398,398,90,90)
        $base.CloseFigure()
        $night = [Drawing.Color]::FromArgb(5,10,29)
        $fill = [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(83,83,858,858),$night,$night,[single]50)
        $mix = [Drawing.Drawing2D.ColorBlend]::new(4)
        $mix.Colors = [Drawing.Color]::Indigo,$night,$night,[Drawing.Color]::Teal
        $mix.Positions = 0,0.3,0.7,1
        $fill.InterpolationColors = $mix
        $g.FillPath($fill,$base)
        $rim = [Drawing.Pen]::new([Drawing.Color]::FromArgb(82,255,255,255),6)
        $g.DrawPath($rim,$base)
        $sea = [Drawing.Pen]::new([Drawing.Color]::FromArgb(94,255,219),79)
        $sea.StartCap = $sea.EndCap = 'Round'
        $g.DrawArc($sea,238,238,548,548,25,-330)
        $blue = [Drawing.Pen]::new([Drawing.Color]::FromArgb(28,153,255),64)
        $blue.StartCap = $blue.EndCap = 'Round'
        $g.DrawBezier($blue,234,527,370,652,426,589,500,500)
        $g.DrawBezier($blue,500,500,580,387,670,396,782,493)
        $buffer = [IO.MemoryStream]::new()
        $bitmap.Save($buffer,[Drawing.Imaging.ImageFormat]::Png)
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$buffer.Length)
        $writer.Write([uint32]$offset)
        $pos = $writer.BaseStream.Position
        $writer.BaseStream.Position = $offset
        $writer.Write($buffer.ToArray())
        $offset += $buffer.Length
        $writer.BaseStream.Position = $pos
        foreach ($item in @($buffer,$blue,$sea,$rim,$base,$fill,$g,$bitmap)) { $item.Dispose() }
    }
} finally { $writer.Dispose() }
