# Xbox 360 Receiver Autofix

[English](README.md) · [한국어](README.ko.md)

Does your Xbox 360 wireless receiver show up as **Unknown device** after you move it to another USB port? This tool helps when the receiver reports hardware ID **`045E:0291`** and Device Manager shows **Code 28**. Install it once to let Windows reconnect its built-in receiver driver when the same error occurs on a new port.

## Check your receiver first

1. Press **Win + X** and open **Device Manager**.
2. Unplug the receiver, then plug it back in. Look for the entry that just appeared, usually under **Other devices**.
3. Open its **Properties → Details**, then select **Hardware Ids**. Look for `USB\VID_045E&PID_0291`.
4. On the **General** tab, check **Device status** for **Code 28**. Windows found the USB device and could not install a driver for it.

Both the hardware ID and error code must match. If the receiver is already working, you can still install the tool to cover future connections.

## Install

Use an x64 Windows PC with the built-in `xusb22.inf` driver and **Windows PowerShell 5.1**. The installer builds the helper locally using the Windows .NET Framework C# compiler.

1. From the folder containing this README, open **Windows PowerShell as administrator** and navigate to this folder if needed.
2. Run:

   ```powershell
   .\install.ps1
   ```

3. Connect the receiver and wait a few seconds. In Device Manager it should appear as **Xbox 360 Wireless Receiver for Windows**, or its localized name.

Administrator access is required to register the **Xbox 360 Receiver Driver Repair** scheduled task and to let it install the driver. The task runs as `SYSTEM` and launches a helper from a protected folder under **Program Files**. To preview the installer, run `.\install.ps1 -WhatIf`.

## Check that the controller works

1. Turn on the Xbox 360 controller. For a new pairing, press the sync button on the receiver and then the sync button on the controller.
2. Press **Win + R**, enter `joy.cpl`, and press **Enter**.
3. Select the controller and open **Properties** to check the buttons and sticks.

If Device Manager shows a healthy receiver and `joy.cpl` is empty, check the controller's power and pairing first.

## How it works

The receiver reports `045E:0291`, while the built-in driver lists `045E:0719` as a supported receiver hardware ID. A driver selected manually in Device Manager can be saved for that device instance. Some receivers get a new instance on a different port, where Windows tries matching drivers again.

The scheduled task runs at boot and when Windows logs a device configuration event without a driver. The helper checks for a present `045E:0291` USB receiver with Code 28 and selects the existing Microsoft-signed `xusb22.inf` entry for that instance. It exits after each check.

## Troubleshoot

- **Still seeing Code 28?** Open **Task Scheduler → Task Scheduler Library**, find **Xbox 360 Receiver Driver Repair**, and check **Last Run Time** and **Last Run Result**.
- **Want to check the receiver and driver selection directly?** Run the helper in diagnostic mode:

  ```powershell
  & (Join-Path $env:ProgramFiles 'Xbox360 Receiver Repair\ReceiverRepair.exe') --check
  ```

- **Reporting an issue?** Include the Windows version from `winver`, the hardware ID, the Device Manager error code, and whether the controller appears in `joy.cpl`.

## Uninstall

From the repository folder, run this in **Windows PowerShell as administrator** to remove the scheduled task and helper:

```powershell
.\uninstall.ps1
```

Use `.\uninstall.ps1 -WhatIf` to preview the removal. Any driver binding Windows already saved can continue to be used on that USB port.

## Tested setup

Automatic recovery was verified on one Windows 11 x64 PC by making Windows detect the same receiver again on its current USB port. The scheduler ran on the driverless-device event, and the receiver started with `xusb22.inf` without a PC reboot.
