param([Parameter(Mandatory)][string]$Pdf,[int]$Page=1,[double]$Left,[double]$Bottom,[double]$Right,[double]$Top,[double]$Scale=1.5,[string]$Language="en-US",[string]$Png)
$ErrorActionPreference="Stop"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[void][Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
[void][Windows.Data.Pdf.PdfDocument,Windows.Data.Pdf,ContentType=WindowsRuntime]
[void][Windows.Data.Pdf.PdfPageRenderOptions,Windows.Data.Pdf,ContentType=WindowsRuntime]
[void][Windows.Storage.Streams.InMemoryRandomAccessStream,Windows.Storage.Streams,ContentType=WindowsRuntime]
[void][Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
[void][Windows.Graphics.Imaging.SoftwareBitmap,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
[void][Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
[void][Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
[void][Windows.Globalization.Language,Windows.Globalization,ContentType=WindowsRuntime]
function Wait-Result31($op,[Type]$type){
 $method=[System.WindowsRuntimeSystemExtensions].GetMethods()|Where-Object {$_.Name -eq "AsTask" -and $_.IsGenericMethod -and $_.GetParameters().Length -eq 1 -and $_.GetGenericArguments().Length -eq 1}|Select-Object -First 1
 $task=$method.MakeGenericMethod($type).Invoke($null,@($op))
 if(!$task.Wait(45000)){throw "Windows OCR timeout"}
 $task.GetAwaiter().GetResult()
}
$inputFile=Wait-Result31 ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Resolve-Path -LiteralPath $Pdf).Path)) ([Windows.Storage.StorageFile])
$doc=Wait-Result31 ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($inputFile)) ([Windows.Data.Pdf.PdfDocument])
$sheet=$doc.GetPage($Page-1)
$stream=New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
try{
 $h=$sheet.Size.Height*.75
 $w=$sheet.Size.Width*.75
 if($Left -lt 0 -or $Bottom -lt 0 -or $Right -gt $w+.1 -or $Top -gt $h+.1 -or $Right -le $Left -or $Top -le $Bottom -or $Scale -le 0){throw "Invalid PDF bounds in pt"}
 $options=New-Object Windows.Data.Pdf.PdfPageRenderOptions
 $rect=$options.SourceRect
 $rect.X=$Left/.75;$rect.Y=($h-$Top)/.75;$rect.Width=($Right-$Left)/.75;$rect.Height=($Top-$Bottom)/.75
 $options.SourceRect=$rect
 $options.DestinationWidth=[Math]::Round(($Right-$Left)*$Scale)
 $options.DestinationHeight=[Math]::Round(($Top-$Bottom)*$Scale)
 if([Math]::Max($options.DestinationWidth,$options.DestinationHeight) -gt [Windows.Media.Ocr.OcrEngine]::MaxImageDimension){throw "Reduce Scale or tile size"}
 $action=[System.WindowsRuntimeSystemExtensions].GetMethods()|Where-Object {$_.Name -eq "AsTask" -and !$_.IsGenericMethod -and $_.GetParameters().Length -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq "IAsyncAction"}|Select-Object -First 1
 $task=$action.Invoke($null,@($sheet.RenderToStreamAsync($stream,$options)))
 if(!$task.Wait(45000)){throw "PDF render timeout"}
 $stream.Seek(0)
 if($Png){$out=[IO.File]::Open($Png,[IO.FileMode]::CreateNew);try{[IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream).CopyTo($out)}finally{$out.Dispose()};$stream.Seek(0)}
 $decoder=Wait-Result31 ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
 $bitmap=Wait-Result31 ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
 $engine=[Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new($Language))
 if(!$engine){throw "OCR language unavailable"}
 $result=Wait-Result31 ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
 $sx=($Right-$Left)/$bitmap.PixelWidth;$sy=($Top-$Bottom)/$bitmap.PixelHeight
 $words=foreach($line in $result.Lines){foreach($word in $line.Words){$b=$word.BoundingRect;[pscustomobject]@{text=$word.Text;left=$Left+$b.X*$sx;top=$Top-$b.Y*$sy;right=$Left+($b.X+$b.Width)*$sx;bottom=$Top-($b.Y+$b.Height)*$sy}}}
 [pscustomobject]@{page=$Page;unit="pt";origin="bottom-left";language=$Language;reviewRequired=$true;text=$result.Text;words=@($words)}|ConvertTo-Json -Depth 5 -Compress
}finally{if($bitmap){$bitmap.Dispose()};$stream.Dispose();$sheet.Dispose()}
