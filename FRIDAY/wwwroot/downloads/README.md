# FRIDAY AI Android APK Directory

Place the built Android installer binary at:

```text
FRIDAY/wwwroot/downloads/friday-ai.apk
```

When present, ASP.NET Core serves it directly at:

```text
/downloads/friday-ai.apk
```

with `Content-Type: application/vnd.android.package-archive` and `Content-Disposition: attachment; filename="friday-ai.apk"`.

Optionally, to display an exact app version next to the download button, set `MobileApp:ApkVersion` in configuration (for example `appsettings.json` or `MobileApp__ApkVersion` environment variable).

