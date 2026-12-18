# Amr3D

مشروعين شغالين مع بعض، في ريبو واحد:

| المجلد | إيه هو |
|---|---|
| [`android/`](android) | **Amr3D stick**: دراع PS4 افتراضي على الأندرويد (بلوتوث HID أو واي فاي) مع تعديل الأزرار وتخطيطات محفوظة ومشاركة بـ QR. |
| [`bridge/`](bridge) | **Amr3D Bridge**: برنامج ويندوز بيحوّل دراعات PS4 الحقيقية ودراع الموبايل إلى دراعات Xbox 360 افتراضية (حتى 4 لاعبين)، وبيقدّم كمان صفحة دراع للأيفون وأي متصفح. |

## البناء
- **الجسر:** GitHub Actions ← "Build bridge (Windows)" ← Artifact `Amr3DBridge` (ملف exe). بيشتغل لما يتغير شيء في `bridge/`.
- **الأندرويد:** GitHub Actions ← "Build APK (Android)" ← Artifact `Amr3D-stick-apk`. بيشتغل لما يتغير شيء في `android/`.
- لإصدار رسمي: tag بالشكل `bridge-v1.0` أو `android-v1.0`.

## البروتوكول بين التطبيقين
الواي فاي UDP على المنفذ 26760، وصفحة الويب TCP على المنفذ 26761. تفاصيل التقرير (9 بايت) في `android/app/src/main/java/com/amr3d/stick/GamepadDescriptor.kt` ومقابله في `bridge/src/Amr3DBridge/Core/PhonePad.cs`.
