# Служба та групова політика по відключення правої кнопки миші

Компілятор:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /r:System.ServiceProcess.dll /out:RcBlock.exe RcBlock.cs
```

Скомпілювати `Main.cs` в `RcBlock.cs`.
`install.ps1` та `RcBlock.cs` закинути в `C:\Windows\System32\GroupPolicy\Machine\Scripts\Startup`
`RcBlock.admx` закинути в `C:\Windows\PolicyDefinitions`
`RcBlock.adml` закинути в `C:\Windows\PolicyDefinitions\en-US`

В gpedit.msc по шляху `Computer Configuration` -> `Windows Settings` -> `Scripts` -> `Startup` -> `PowerShell scripts` нажати 
`add`, додати `install.ps1` та `ok`.

Через `mmc` додаємо плагін групової політики та обираємо там користувача `User`.
В саміх групових політиках обираємо `User Configuration` -> `Administrative Templates` -> `RcBlock` -> `Disable the right mouse button` 
-> `Enabled` -> `ok` потім зберігаємо.

Перезавантажити пристрій.
Увійти як користувач. 

It's all.