<p align="center">
  <img src="src/VlanManager.App/Assets/logo.svg" width="96" alt="VLAN Manager logo">
</p>

<h1 align="center">VLAN Manager</h1>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/.NET-8-512BD4" alt=".NET 8">
  <img src="https://img.shields.io/badge/UI-WinUI%203-00B7C3" alt="WinUI 3">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-107C10" alt="MIT license"></a>
</p>

<p align="center"><b>English</b> · <a href="#العربية">العربية</a></p>

VLAN Manager is a free, open-source Windows app that runs your normal internet connection and several separate VLANs over one Ethernet port, at the same time.

## Why use it?

A VLAN is a separate network that shares the same cable. Windows normally puts a port on one network at a time, so reaching a lab or a management network means changing settings back and forth, or buying another network card.

- **Students:** practise VLANs, trunks and subnets on a real switch, without losing your internet connection.
- **Labs:** reach several isolated networks from one PC and one cable.
- **Network engineers:** keep management, test and internet connections open side by side, and check each one separately.

## Features

- **DHCP internet and static VLANs together:** for example, internet over DHCP, VLAN 10 - Management on `192.168.10.10/24`, and VLAN 20 - Lab on `10.10.20.10/24`.
- **A separate adapter for each VLAN:** changing one does not affect the others.
- **Ping from any address:** send a ping from one exact IP address or interface, so you know whether *that* VLAN works. The app suggests targets such as the gateway and DNS servers.
- **Pause and resume an IP address:** take a static address offline with a switch and bring it back later, without typing it again.
- **MAC address and DNS per interface:** automatic, or your own values.
- **Port Guard:** block ports in Windows Firewall with a switch, for all interfaces or just one.
- **Profiles and log:** save a full setup, restore it later, and see every command the app ran.
- **English and Arabic:** switch languages in Settings.

## Download and install

| Download | Best for |
| --- | --- |
| [**VlanManager-1.4.0-Setup.exe**](../../releases/download/v1.4.0/VlanManager-1.4.0-Setup.exe) | Most people |
| [VlanManager-1.4.0-Portable-win-x64.zip](../../releases/download/v1.4.0/VlanManager-1.4.0-Portable-win-x64.zip) | Using the app without installing it |

Newer versions appear on the [Releases page](../../releases/latest).

1. Download **VlanManager-1.4.0-Setup.exe** and double-click it.
2. If Windows shows "Windows protected your PC", choose **More info → Run anyway**. This appears because the app is not code-signed, as with many small open-source projects. Only do this for files from this repository's Releases page.
3. Choose **Yes** when Windows asks for permission, then follow the installer.

VLAN Manager is then in the Start menu. You don't need to install .NET.

**Portable version:** extract the whole zip and run `VlanManager.exe` inside the folder. The .exe does not work without the files next to it. Because the app runs as administrator, keep the folder somewhere only administrators can change, such as `C:\Program Files`.

**To uninstall:** open **Windows Settings → Apps**. Your VLANs keep working after the app is gone, so if you no longer want them, choose **Remove trunk** in the app first. Port Guard rules also stay in Windows Firewall until you remove them.

### What you need

- Windows 10 version 2004 or later, or Windows 11, 64-bit.
- Administrator rights.
- For VLANs: Windows Pro, Enterprise or Education, because they use Hyper-V. Ping, IPv4 addresses and Port Guard also work on Windows Home.
- A network switch port that carries the VLANs you want (a trunk or tagged port).

## How to use it

If the app says that VLANs need Hyper-V, choose **Turn on Hyper-V** and restart the PC first.

1. **Initialize the trunk.** On the **Interfaces** page, choose **Initialize VLAN trunk** on your Ethernet port. The connection drops for a few seconds, then your internet comes back.
2. **Add a VLAN.** Choose **Add interface**, enter the VLAN ID, and pick DHCP or a static IP address. On an isolated network, leave the gateway empty so that internet traffic stays on your main connection.
3. **Test it with Ping.** Choose **Ping** on the new interface, pick a target on that VLAN, and choose **Start**. Green means the target replied.

### Good to know

- **Ping is blocked?** A VPN with a kill switch can stop it, and the app then says so. Pause the VPN and try again.
- **Ping another device, not this PC.** A ping between two addresses of the same PC never reaches the network.
- Windows has one routing table for all adapters, so "separate" means separate adapters and VLANs, not separate routing.
- Changing the MAC address of an added interface interrupts it for a few seconds. Two interfaces can share a MAC address only if they are on different VLANs.
- A VLAN ID set in the network card's driver blocks the trunk. The app warns you and sets it to 0 when it creates the trunk.
- Only use MAC addresses and VLANs you are allowed to use on your network.

## Build from source and contribute

VLAN Manager is open source under the [MIT License](LICENSE). Students and developers are welcome to read the code, fork it, report problems in Issues and send pull requests.

You need the .NET 8 SDK or later. From the repository folder:

```powershell
dotnet build VlanManager.sln
dotnet test tests/VlanManager.Core.Tests
dotnet publish src/VlanManager.App -c Release -p:SelfContained=true -o artifacts/VlanManager
```

Then start `artifacts\VlanManager\VlanManager.exe`. The tests never change your network. To run them in Arabic, set `$env:VLANMANAGER_TEST_LANGUAGE = 'ar'` first.

To build the installer and the portable zip, install [Inno Setup](https://jrsoftware.org/isinfo.php) 6.7 or later, then run:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
```

| Path | Contents |
| --- | --- |
| `src/VlanManager.Core/Services/` | Network, ping, profile, pause and translation logic |
| `src/VlanManager.Core/Scripts/` | PowerShell for Hyper-V, IP and firewall changes |
| `src/VlanManager.App/` | WinUI 3 interface |
| `src/VlanManager.App/Strings/` | English and Arabic text |
| `src/VlanManager.App/Assets/` | Logo and icons, generated by `tools/build-icons.py` |
| `tools/` | Installer, release and icon scripts |

Settings, profiles and paused addresses are stored on your PC in `%LOCALAPPDATA%\VlanManager`, outside the repository.

---

<div dir="rtl">

## العربية

‏VLAN Manager تطبيق مجاني ومفتوح المصدر لنظام Windows، يتيح لك استخدام الإنترنت العادي مع عدة شبكات VLAN منفصلة في الوقت نفسه وعبر منفذ Ethernet واحد.

### فوائد البرنامج

شبكة VLAN هي شبكة منفصلة تشارك غيرها الكابل نفسه. يضع Windows المنفذ عادةً على شبكة واحدة في كل مرة، فيتطلب الوصول إلى شبكة المختبر أو الإدارة تغيير الإعدادات ذهابًا وإيابًا أو شراء بطاقة شبكة أخرى.

- **للطلاب:** تدرّب على شبكات VLAN والـ Trunk والشبكات الفرعية على سويتش حقيقي من دون أن ينقطع عنك الإنترنت.
- **للمختبرات:** الوصول إلى عدة شبكات معزولة من جهاز واحد وكابل واحد.
- **لمهندسي الشبكات:** إبقاء اتصالات الإدارة والاختبار والإنترنت مفتوحة معًا، وفحص كل منها على حدة.

### المميزات

- **إنترنت DHCP مع شبكات VLAN بعناوين ثابتة:** مثل الإنترنت عبر DHCP، مع VLAN 10 للإدارة وVLAN 20 للمختبر.
- **محوّل منفصل لكل شبكة VLAN:** تعديل أحدها لا يؤثر في غيره.
- **فحص الاتصال (Ping) من أي عنوان:** يُرسَل الفحص من عنوان IP أو واجهة بعينها، فتعرف هل تعمل شبكة VLAN تلك تحديدًا. ويقترح التطبيق أهدافًا مثل البوابة وخوادم DNS.
- **إيقاف أي عنوان IP مؤقتًا واستئنافه:** بمفتاح واحد ومن دون إعادة كتابته.
- **عنوان MAC وخوادم DNS لكل واجهة:** تلقائية أو بالقيم التي تختارها.
- **حماية المنافذ:** حظر المنافذ في جدار حماية Windows لكل الواجهات أو لواجهة واحدة.
- **ملفات التعريف والسجل:** حفظ الإعداد كاملًا واستعادته، وعرض كل أمر نفّذه التطبيق.
- **العربية والإنجليزية:** يمكنك تغيير اللغة من الإعدادات.

### التحميل والتنصيب السهل

| الملف | مناسب لـ |
| --- | --- |
| [**VlanManager-1.4.0-Setup.exe**](../../releases/download/v1.4.0/VlanManager-1.4.0-Setup.exe) | معظم المستخدمين |
| [VlanManager-1.4.0-Portable-win-x64.zip](../../releases/download/v1.4.0/VlanManager-1.4.0-Portable-win-x64.zip) | استخدام التطبيق من دون تنصيب |

تجد الإصدارات الأحدث في [صفحة الإصدارات](../../releases/latest).

1. حمّل ملف التنصيب **VlanManager-1.4.0-Setup.exe** وانقر عليه نقرًا مزدوجًا.
2. إذا ظهرت رسالة "Windows protected your PC"، فاختر **More info** (مزيد من المعلومات) ثم **Run anyway** (التشغيل على أي حال). تظهر الرسالة لأن التطبيق غير موقّع رقميًا، مثل كثير من المشاريع الصغيرة مفتوحة المصدر. افعل ذلك فقط مع الملفات المحمّلة من صفحة الإصدارات هذه.
3. اختر **نعم** عندما يطلب Windows الإذن، ثم اتبع خطوات التنصيب.

ستجد VLAN Manager بعد ذلك في قائمة ابدأ. لا حاجة إلى تنصيب Microsoft .NET.

**النسخة المحمولة:** فك ضغط الملف كاملًا، ثم شغّل `VlanManager.exe` من داخل المجلد. لا يعمل هذا الملف من دون الملفات المجاورة له. ولأن التطبيق يعمل بصلاحيات المسؤول، ضع المجلد في مكان لا يعدّله إلا المسؤولون، مثل `C:\Program Files`.

**لإلغاء التنصيب:** افتح **إعدادات Windows ← التطبيقات**. تبقى شبكات VLAN تعمل بعد حذف التطبيق، فإذا لم تعد تريدها فاختر **إزالة الـ Trunk** من التطبيق أولًا. وتبقى قواعد حماية المنافذ أيضًا في جدار حماية Windows حتى تزيلها.

#### المتطلبات

- ‏Windows 10 (الإصدار 2004 أو أحدث) أو Windows 11، بنظام 64 بت.
- صلاحيات المسؤول.
- لشبكات VLAN: إصدار Windows Pro أو Enterprise أو Education، لأنها تعتمد على Hyper-V. أما فحص الاتصال وعناوين IPv4 وحماية المنافذ فتعمل على Windows Home أيضًا.
- منفذ سويتش يمرّر شبكات VLAN التي تريدها (منفذ Trunk أو موسوم).

### طريقة التشغيل والاستخدام

إذا أخبرك التطبيق أن شبكات VLAN تحتاج إلى Hyper-V، فاختر **تشغيل Hyper-V** وأعد تشغيل الجهاز أولًا.

1. **هيّئ الـ Trunk:** في صفحة **الواجهات**، اختر **تهيئة VLAN Trunk** على منفذ Ethernet. ينقطع الاتصال بضع ثوانٍ ثم يعود الإنترنت.
2. **أضف شبكة VLAN:** اختر **إضافة واجهة**، وأدخل رقم VLAN، ثم اختر DHCP أو عنوان IP ثابتًا. في الشبكات المعزولة، اترك البوابة فارغة ليبقى الإنترنت على الاتصال الرئيسي.
3. **افحص الاتصال:** اختر **فحص الاتصال (Ping)** على الواجهة الجديدة، وحدّد هدفًا داخل شبكة VLAN تلك، ثم اختر **بدء**. اللون الأخضر يعني أن الهدف استجاب.

#### معلومات مفيدة

- **الفحص محظور؟** قد تمنعه شبكة VPN فيها ميزة Kill Switch، ويخبرك التطبيق بذلك. أوقف الـ VPN مؤقتًا وحاول مرة أخرى.
- **افحص جهازًا آخر، لا جهازك نفسه:** الفحص بين عنوانين على الجهاز نفسه لا يصل إلى الشبكة.
- استخدم فقط عناوين MAC وشبكات VLAN المسموح لك باستخدامها في شبكتك.

### التطوير والبناء من المصدر

‏VLAN Manager مفتوح المصدر برخصة [MIT](LICENSE). نرحّب بالطلاب والمطورين لقراءة الكود ونسخه (Fork) والإبلاغ عن المشكلات في Issues وإرسال التحسينات عبر Pull Requests.

تحتاج إلى Microsoft .NET 8 SDK أو أحدث. نفّذ هذه الأوامر من مجلد المشروع:

</div>

```powershell
dotnet build VlanManager.sln
dotnet test tests/VlanManager.Core.Tests
dotnet publish src/VlanManager.App -c Release -p:SelfContained=true -o artifacts/VlanManager
```

<div dir="rtl">

لبناء ملف التنصيب والنسخة المحمولة، نصّب [Inno Setup](https://jrsoftware.org/isinfo.php) 6.7 أو أحدث، ثم نفّذ:

</div>

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
```
