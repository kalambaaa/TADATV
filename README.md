# TADATV · QO-100 DATV İstasyonu

Windows için, analog göstergeli, eski cihaz görünümlü QO-100 (Es'hail-2) DATV alıcı-vericisi. PlutoSDR ile izler ve yayın yapar, bütün bandı tarar. Kurulum gerektirmez.

*A vintage-looking QO-100 (Es'hail-2) DATV receiver and transmitter for Windows with analog meters. Works with PlutoSDR, scans both transponders and carries the full band plan. No installation. Turkish interface.*

![TADATV deneme kipinde, yapay sinyallerle](ekran.png)

*Ekran görüntüsü deneme kipindendir; sinyaller yapaydır.*

## Kullanım videosu

https://github.com/user-attachments/assets/8de45516-0f02-48eb-b329-d58ee175cb0a

Türkçe anlatımlı, 3 dakika 41 saniye. Önce QO-100 ve DATV'yi, sonra programın kullanımını anlatır. Videodaki sinyaller yapaydır.

## Kullanım

1. **Releases** bölümünden `TADATV.exe` dosyasını indirip kendi klasörüne koyun ve çalıştırın.
2. Program **DENEME** konumunda açılır: sinyaller yapaydır, hiçbir şey yayınlanmaz.
3. Pluto'yu bağlayın, soldaki anahtarı **CANLI** yapın, **ALICI**'yı açın ve **BEACON**'a basın.
4. **TARA** ile bandı tarayın; listedeki yayına basınca alıcı oraya geçer.

Yayın yapma, güç ayarı ve sorun giderme: [KULLANIM.md](KULLANIM.md)

EXE imzalı olmadığından Windows ilk açılışta SmartScreen uyarısı gösterebilir.

## Gerekenler

| Ne | Ne için |
| --- | --- |
| Windows 10 ya da 11, 64 bit | Program |
| Microsoft Edge | Panel penceresi |
| [FFmpeg](https://ffmpeg.org/download.html) | Görüntüyü açmak ve sıkıştırmak. `winget install Gyan.FFmpeg` yeter |
| PlutoSDR | Alış ve yayın |
| RTL-SDR (isteğe bağlı) | Yalnız alış. `rtlsdr.dll` ve `libusb-1.0.dll` programın yanında durmalı; [RTL-SDR Blog sürümlerinden](https://github.com/rtlsdrblog/rtl-sdr-blog/releases) alınabilir |

## Özellikler

- Kendi DVB-S2 alıcısı ve modülatörü; başka bir SDR programı gerekmez
- 17 analog gösterge: sinyal, C/N, MER, çözme marjı, frekans kayması, faz hatası, taşıyıcı fazı, güç, sıcaklık ve ötekiler
- Faz osiloskobu ve iki transponderi yan yana gösteren skala
- Dar ve geniş bandın tamamını tarama, bulunan yayınları listeleme
- Resmî band planının tamamı; satıra ya da kanala basınca ayarlanır
- Dar bantta SSB ve CW dinleme
- Test kartı, kamera, ekran, dosya ya da OBS'ten yayın
- Yayın güvenliği: beacon'a göre güç sınırlayıcı, süre sınırı, beacon bölgesi ve dolu kanal koruması, panel kapanınca yayını kesme

## Sınama durumu

Alıcı, modülatör, tarama ve yayın güvenliği; kayıtlarla ve bir PlutoSDR + uydu benzetimiyle denendi. PlutoSDR'den alış gerçek aygıtla açıldı. Uydudan dönen yayın, RTL-SDR, kamera ve mikrofon henüz doğrulanmadı. Yalnız DVB-S2 çözer; eski DVB-S yayınlarını çözmez.

## Kaynaktan derleme

Windows ile gelen .NET Framework derleyicisi yeterlidir:

```powershell
.\derle.bat
```

| Klasör | İçerik |
| --- | --- |
| `src` | Radyo sürücüleri, DVB-S2 alıcı ve modülatör, tarama, yayın güvenliği |
| `web` | Panel |
| `test` | Ölçüm, alıcı ve tarama sınamaları, PlutoSDR + uydu benzetimi |

## Kaynaklar

- Band planı: [AMSAT-DL dar bant](https://amsat-dl.org/en/p4-a-nb-transponder-bandplan-and-operating-guidelines/), [AMSAT-DL / BATC geniş bant, sürüm 3](https://wiki.batc.org.uk/images/a/a2/QO-100_WB_Bandplan_V3.pdf)
- DVB-S2: ETSI EN 302 307-1
- Düşük örnek hızı süzgecinin katsayıları: [libad9361-iio](https://github.com/analogdevicesinc/libad9361-iio) (Analog Devices, LGPL)

Uydudan yayın yapmak için amatör telsizcilik belgesi gerekir.
