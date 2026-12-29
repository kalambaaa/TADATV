# TADATV

QO-100 geniş bant transponderinde DATV izlemek ve yayınlamak için bağımsız bir Windows programı. `TADATV.exe` dosyasını açın; panel kendi penceresinde gelir. Pencereyi kapatınca program da kapanır, yayındaysa yayın hemen kesilir.

## Gerekenler

| Ne | Ne için |
|---|---|
| PlutoSDR | Alış ve yayın |
| RTL-SDR | Yalnız alış |
| FFmpeg | Görüntüyü sıkıştırmak ve açmak. Kuruluysa program kendi bulur |
| 9750 MHz LNB | Farklıysa değerini servis kapağına yazın |

- Pluto normalde `192.168.2.1` adresindedir. Değiştirdiyseniz servis kapağına yazın.
- RTL-SDR için `rtlsdr.dll` ve `libusb-1.0.dll`, programla aynı klasörde durmalı. Aygıtın WinUSB sürücüsü (Zadig) kurulu olmalı.
- SDRangel gerekmez. Aynı radyoyu kullanan başka programları kapatın.

## İlk açılış

Program DENEME konumunda açılır: sinyaller yapaydır, hiçbir şey yayınlanmaz. Düğmeleri burada rahatça deneyebilirsiniz.

## İzlemek

1. Sol üstteki anahtarı **CANLI** yapın.
2. **SERVİS** kapağından alıcıyı seçin.
3. **ALICI** anahtarını açın, **BEACON** düğmesine basın. Beacon 10491,500 MHz'de, 1500 kS'dir.
4. Kilitlenince servis kapağındaki **BEACON'DAN ÖLÇ** ile LNB kaymasını düzeltin.
5. Başka bir istasyon için skalaya tıklayın ya da büyük düğmeyi çevirin, sonra sembol hızını seçin. Modülasyonu ve hata düzeltme oranını program kendi bulur.

**KAYIT** gelen yayını `kayitlar` klasörüne `.ts` olarak yazar.

## Bütün bandı taramak

Skalanın solundaki tuşlar:

| Tuş | Ne yapar |
|---|---|
| TÜM BAND | Dar ve geniş bant transponderi yan yana. Dar bant büyütülmüş çizilir |
| DAR | 10489,500 – 10490,000 MHz: CW, sayısal kipler, SSB, beacon'lar, acil durum frekansı |
| GENİŞ | 10490,500 – 10499,500 MHz: beacon, geniş, dar ve çok dar DATV kanalları |
| TARA | Bandı baştan sona dolaşır, bulduğu yayınları ekranda listeler. Bir tur 2-3 saniye sürer |
| PLAN | Resmî band planının tamamı; satıra ya da kanala basınca alıcı oraya gider |

- Listedeki yayına ya da skaladaki sarı üçgene basınca tarama durur, alıcı o frekansa ve sembol hızına geçer.
- Dar bantta CW ve SSB sesi dinlenir. Akort adımı 1 kHz, **İNCE** ile 0,1 kHz'dir. DENEME konumunda ses yoktur.
- Program dar bantta yayın yapmaz.
- İki transponder ayrı polarizasyondadır: dar bant dikey (LNB 13 V), geniş bant yatay (LNB 18 V). Tek LNB beslemesiyle genellikle yalnız biri güçlü gelir; öbürünü görmek için LNB gerilimini değiştirin.
- Yayındayken tarama, tararken yayın yapılamaz.

## Yayın yapmak

Yayın için amatör telsiz lisansı gerekir.

1. Servis kapağına çağrı işaretinizi yazın.
2. Önce **BEACON**'a ayarlayıp birkaç saniye bekleyin. Güç sınırlayıcı beacon'ı ölçü alır.
3. Boş bir kanala geçin. 333 kS ve altı için 10497 MHz üstünü seçin.
4. Kaynağı seçin: test kartı, kamera, ekran, dosya ya da OBS.
5. **HAZIRLIK**'ı açın; küçük ekranda göndereceğiniz görüntü belirir.
6. **GÜÇ** düğmesini kısık tutun (−40 dB gibi), **EMNİYET**'i açın, **YAYIN**'a basın.
7. BEACON'A GÖRE göstergesine bakarak gücü yavaşça artırın. İğne −1 dB'yi geçmemeli.

OBS'te yayın adresi `rtmp://127.0.0.1:1935/live`, anahtar `qo100`. Önce HAZIRLIK'ı açın, sonra OBS'te yayını başlatın.

**KİLİTLİ** konumunda alıcı yayına geçerken sizin sembol hızınıza geçer, böylece dönen görüntünüzü görürsünüz.

1000 kS ve altında program Pluto'yu daha düşük örnek hızında çalıştırır; bağlantıya binen yük azalır. Bu durumda Pluto aynı GÜÇ ayarında 6 dB kadar daha az güç verir. Gücü yine göstergeye bakarak ayarlayın.

### Yayını kendiliğinden kesen durumlar

- Panel kapanırsa ya da bağlantısı koparsa (en geç 9 saniyede)
- Süre sınırı dolarsa (10 dakika, servis kapağından değişir)
- Kodlayıcı durursa, Pluto koparsa ya da bilgisayar uykuya geçerse

Program ayrıca beacon bölgesinde, transponder dışında ve dolu kanalda yayını başlatmaz. Güç sınırlayıcı, sinyaliniz beacon'ın 1 dB altını aşarsa gücü kısar.

**"Vericinin sustuğu doğrulanamadı"** uyarısı çıkarsa güç katının elektriğini kesin.

## Göstergeler

| Alıcı | Anlamı |
|---|---|
| SİNYAL | Kanaldaki toplam güç |
| C/N | Taşıyıcı/gürültü oranı |
| MER | Çözülen sinyalin kalitesi |
| ÇÖZME MARJI | Görüntü kopana kadar kalan pay. 0'ın altında görüntü gider |
| FREKANS KAYMASI | Ayarlanan frekanstan sapma |
| FAZ HATASI, TAŞIYICI FAZI | Fazdaki titreme ve anlık faz açısı |
| TS HIZI, TS HATASI | Gelen veri hızı ve bozuk paketler |
| SES | Ses düzeyi |

| Verici | Anlamı |
|---|---|
| TX SEVİYESİ | Pluto çıkışındaki zayıflatma |
| MODÜLATÖR | Sayısal çıkış düzeyi, normalde −7 dB |
| BEACON'A GÖRE | Uydudan dönen sinyalinizin beacon'a göre yoğunluğu |
| TS DOLULUĞU | Hattın ne kadarı görüntü ve sesle dolu |
| MİKROFON, SICAKLIK, YAYIN SÜRESİ | Adı üstünde |

## Sorun çıkarsa

- **"Örnek yetişmiyor" ya da "veri eksik":** bağlantı yavaştır. Program alışta örnek hızını kendisi düşürür. Yetmezse daha düşük sembol hızı seçin ya da Pluto'yu doğrudan bilgisayarın USB girişine takın. 1500 kS yayın hızlı bağlantı ister.
- **Taramada "LNB +… kHz" yazıyor:** LNB'niz o kadar kaymış. BEACON'a gidip BEACON'DAN ÖLÇ ile düzeltin.
- **Görüntü yok, sinyal var:** sembol hızı yanlıştır ya da LNB kayması büyüktür; BEACON'DAN ÖLÇ ile düzeltin.
- **RTL-SDR açılmıyor:** başka bir program kullanıyor olabilir.
- Ayrıntılar program klasöründeki `gunluk.txt` dosyasındadır.

## Sınırlar

- Yalnız DVB-S2 çözer. Eski DVB-S yayınları çözmez.
- Tarama, dar bant dinleme ve düşük örnek hızı gerçek Pluto'yla henüz denenmedi; RTL-SDR hiç denenmedi. Sınamalar kayıtlar ve bir Pluto + uydu benzetimiyle yapıldı.
- Tarama, gürültünün biraz üstüne çıkan yayınları bulur; çok zayıf olanları kaçırabilir.
- Kamera ve mikrofonla yayın denenmedi.

## Kaynak kod

`src` ve `web` klasörlerindedir. `derle.bat` programı yeniden derler; Windows'taki C# derleyicisi yeter. `test` klasöründe alıcı, ölçüm, tarama ve Pluto benzetimi sınamaları var. Band planı kaynakları: [AMSAT-DL dar bant](https://amsat-dl.org/en/p4-a-nb-transponder-bandplan-and-operating-guidelines/), [AMSAT-DL / BATC geniş bant, sürüm 3](https://wiki.batc.org.uk/images/a/a2/QO-100_WB_Bandplan_V3.pdf). `rtlsdr.dll` (GPL-2) ve `libusb-1.0.dll` (LGPL-2.1) açık kaynaklı kitaplıklardır.
