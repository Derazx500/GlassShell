# GlassShell

Utilidad nativa y ultraligera para Windows 11: una **Isla Dinámica** con material "Liquid Glass" real (desenfoque de fondo en dos pasadas, aberración cromática, grano y borde especular que sigue al cursor) y controles multimedia del sistema (SMTC).

- Win32 + `Windows.UI.Composition` en C# / .NET 9, sin WinUI, Win2D, Electron ni WebView.
- En reposo: ~0 % CPU, 0 % GPU, ~13 MB de RAM privada. Las animaciones (resortes) corren en el compositor de Windows y se detienen solas.
- Se oculta automáticamente con juegos o presentaciones a pantalla completa.

## Compilar

```powershell
dotnet build
```

Clic derecho sobre la isla para cerrarla.

## Firma de código

Los binarios sin firma los bloquea Smart App Control. Con el certificado instalado (por ejemplo Certum SimplySign), el build firma `GlassShell.exe` y `GlassShell.dll` si defines la huella del certificado:

```powershell
$env:SignThumbprint = "<huella SHA-1 del certificado>"
dotnet build
```
