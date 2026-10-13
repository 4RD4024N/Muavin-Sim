# HANDOFF — Muavin Sim

Tarih: 2026-09-28 · Son commit: `a1c9147` (main)

Unity 6 (6000.6.0f1), URP, Netcode for GameObjects ve yeni Input System kullanılıyor.

## Çalışma kuralları

- Kod değişikliğinden sonra `graphify update .` çalıştır (CLAUDE.md).
- Commit yalnızca kullanıcı "commit and push" dediğinde yapılır.
  - Commit'ler `main` dalına gider.
  - Commit mesajının sonuna `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` eklenir.
- Commit'e girmeyecek dosyalar:
  - `Assets/_Recovery/` ve `Assets/_Recovery.meta`
  - `Assets/Scripts/Vehicles/VehicleWheelTuning.cs(.meta)`
  - `Assets/Data/VehicleWheelTuning.asset(.meta)`
- Sahne kodla kurulur. Elle düzenlenmez; menüden yeniden üretilir: `Tools > Set Up Multiplayer Foundation` (`PlayerSceneSetup.SetupPlayer`).
- Unity kapalıysa sahne batch modda kurulabilir. Açık olup olmadığını `tasklist | grep -ci unity.exe` ile kontrol et.
  ```
  "/c/Program Files/Unity/Hub/Editor/6000.6.0f1/Editor/Unity.exe" -batchmode -nographics -quit \
    -projectPath "$(pwd -W)" -executeMethod PlayerSceneSetup.SetupPlayer -logFile <log>
  ```
  Unity açıksa kullanıcıdan menüyü çalıştırmasını iste.
- Batch testleri için geçici `Assets/Editor/TempBusProbe.cs` yazılır. İş bitince `.meta` dosyasıyla birlikte silinir.

## Alınan kararlar

### Sahne ve ağ

- Bütün sahne editör script'iyle kurulur. NetworkObject'ler sahnede önceden hazır durur; runtime'da spawn yapılmaz.
- Private serialized alanlar reflection ile atanır.
- RPC isimleri `...Rpc` ile biter.
- Senkron zaman aşımları `NetworkManager.ServerTime.Time` ile tutulur.

### Otobüs modeli ve collider'lar

- Model: `Bus_Big.glb` (2026-09-28'de yenisiyle değiştirildi). Gerçek boyutta (13.3 × 2.5 × 3.8 m), yani ölçek 1.
  - Parçalar `Bus_Coach_HD` altında. Model uzunluğu Z'de, ön -Z'de, kapılar sağda.
  - Oyunun geri kalanı otobüsü "ön local -X, genişlik Z" olarak okuyor. Bu yüzden `SetupBusModel` parçaları düz bir `Bus` köküne 90° Y döndürerek taşıyor: ön -X, kapı tarafı +Z. Runtime kodu değişmedi.
- Parçalar isimle bulunuyor:
  - `Bus_Body`, `Int_Floors`, `Seat_Driver`, `Int_Galley`.
  - `Door_*` kapı kanatları. Yolcu kapısı `Door_Middle`, şoför `Trigger_FrontDoor` işaretinin dışından iner.
  - Tekerlekler `Wheel_Front/Drive/Tag_L/R`. Önler döner.
- Koltuklar isimdeki numaralardan gelir: `Seat_07`, `Seat_02-03`, `Seat_28-32_RearBench`. Blok içinde soldan sağa numaralanır; 32 koltuk var, 2+1 düzeni. Kalça noktası minder üstünde (mesh'ten ölçülür).
- Collider'lar:
  - Kapı açıklıklı duvarlar.
  - `Int_Floors`'un yukarı bakan her yüzüne bir slab. Basamaklar ≤ 26 cm; CC doğrudan çıkıyor, rampa yok.
  - Tekerlek merkezi yüksekliğinde taban plakası; en alt basamakların altı açık.
  - Koltuk blokları, `Seat_Driver`/`Seat_Muavin` kutuları, `Int_Dashboard`/`Int_Partitions` için parça başına kutu.
  - `Int_LuggageBays`, `WheelWells`, `Rail_*` ve genel "içerideki her şey" döngüsü bilerek dışarıda; AABB'leri merdiveni kapatır.
- Çay, su, kolonya, kek, meyve suyu ve soda `Int_Galley` tezgâhında önden arkaya yan yana: görünmez collider bölümleri, eşyalar tezgâh üstünde. Modeller `Models/equipments`; eldeki modeller `Resources/DrinkProps`. Sadece çay dökülür (su kapalı şişede).
- Malzemeler: modelin kendi malzemeleri `Assets/Materials/Bus/<isim>.mat` olarak URP Lit kopyalanır. Bir kez oluşturulur, sonraki düzenlemeler korunur. Cam saydam.
- Kök BoxCollider kapalıdır; sadece `hullExtents` için tutulur (atalet hesabı ve RoadGenerator).
- Oyuncu `cabinVolume` içindeyken otobüse parent olur. Otobüsün içinde FPS kamera zorunludur.

### Sürüş

- Araç raycast tekerleklidir.
- Şanzıman 12 vitesli AMT'dir:
  - Overdrive oranlar (12. vites 0.84), final oran 3.0. Tork tepe 1320 Nm (2026-10-01'de kullanıcı isteğiyle ~%20 artırıldı, önce 1100), 1900 rpm'de 1270. Otomatik vites 1350–1900 rpm'de büyütür.
  - Kalkış debriyajı 1100 rpm'de.
  - Turbo gecikmesi var.
  - Otomatik mod 3. vitesten (7.75) başlar ve başlangıç vitesinin altına inmez; bu, kalkışta kickdown'ı önler.
- Direnç: CdA 3.1 (aerodinamik modern otobüs; 4.8 ile ~130 km/h'yi geçemiyordu), rolling 0.008.
- Azami hız 41.7 m/s (150 km/h). Boşken ~90 sn, dolu ~135 sn'de ulaşılır (simülasyonla hesaplandı).
- Hız sabitleyici: C (sürücü makinesinde; S, el freni, kapı veya geri vites kapatır).
- Kapı açıkken interlock devrededir: gaz 0'lanır, kapı freni uygulanır.

### Oynanış kuralları (TripManager)

- Hız sınırı 100 km/h. Sürüş ayaklarında 500–900 m'de bir radar çıkar (300 m ileride, kapı tarafında). +5 km/h toleransın üstü ceza: 300 TL + km/h başına 20 TL.
- Yolcular sınırın 10 km/h üstünde memnuniyet kaybeder ve arada bir şikâyet eder.
- Varış saati otogardan çıkışta belirlenir: iki ayak 70 km/h ortalamayla + mola + 90 sn. Zamanında varış +300 TL, geç varış dakika başına -100 TL.
- Duraklarda uzaktan görünen ışık sütunu var. H tuşu kontroller kartını açar (`ControlsHelp`).
- Yük kütlesi yolcu başına 75 kg, bagaj başına 15 kg'dır. Her 0.5 saniyede kütle, atalet ve süspansiyon güncellenir.

### Ses

- Motor rölantisi ve turbo ıslığı gerçek kayıttan: `Assets/Sounds/Neoplan V8 Mercedes OM 442 LA Sound.mp3`.
  - Kayıtta konuşma var: yaklaşık 3.2–5.3, 12–13.4, 21.3–26, 31.5–32.3, 44.8–46.3 sn ve 51.2 sn sonrası. Bu bölgeler kullanılmaz.
  - `Resources/Audio/EngineIdle_V8.wav`: 35–39 sn aralığındaki bas ağırlıklı rölantiden (~670 rpm) seamless loop.
  - `Resources/Audio/TurboWhistle.wav`: 16–21 sn aralığındaki gaz sonrası ıslıktan (~1.7–2.5 kHz); sabit 2.8 kHz'e taşındı.
  - Kayıttan gelen rölanti 950–1500 rpm arasında prosedürel loop'a crossfade olur. Prosedürel loop da artık V8.
  - Kullanıcı isteği: kalın, derinden gelen ses; tizler maskeli. Rölanti WAV'ı +7 dB bas (<180 Hz), 1.8 kHz üstü yumuşak raf filtresiyle ~-10 dB. Oyunda Q 0.7'lik low-pass gazla 900 Hz'den 3.2 kHz'e açılır. Turbo 2.6 kHz low-pass arkasında ve daha kısık; `recordedIdleRpm` 720 (kayıt biraz daha pes çalar).
- Diğer sesler prosedürel ve seamless loop'tur:
  - Tonlar tam Hz katlarından oluşur.
  - Gürültü dairesel filtreden geçer.
  - Darbeler loop sınırında sarar.
- Ayar referansı: `Assets/Sounds/Military Diesel Truck Turbo Whistle.mp3`. Kullanıcı isteğiyle bundan daha kalın (bas ağırlıklı motor ve egzoz) ve turbo daha sessiz, temiz bir ıslık.
- Kapı ve vites tıslaması için `ProceduralAudio.AirHiss` kullanılır.

### İnsan figürleri

- Boy 1.75, figür ölçeği 0.85, kalça yüksekliği 0.85.
- NPC'lerin eni 0.6 ölçekte; koltuğa sığmaları için.
- Oyuncunun CharacterController ayarları:
  - Yarıçap 0.22.
  - Step 0.45, slope 60.
  - Kamera y = 1.5.

### İçecekler

- Bardak ve kettle modelleri `ModelFit` ile ölçeklenir.
- `Resources/DrinkProps` asset'i sahne kurulurken oluşturulur. Bu sayede sahneye bağlamadan yüklenebilir.

### Core loop (2026-09-29, batch play-mode testiyle doğrulandı)

- Seferler ardışık: her sefer bir öncekinin vardığı otogardan başlar. İlk sefer host başlayınca `TripManager` tarafından açılır.
- Havuzlar: 12 yolcu (`NpcFollower`/`Passenger`, gizli bekler) ve 45 bagaj (`BaggagePickup`, her boy × renk 5 adet). Her sefer bunlardan seçer, bilet ve bagaj kodlarını çalışma anında üretir. Yolcu sayısı: 2 + host seviyesi (3–12).
- Akış: otogarda bagajları otobüsün bagaj bölmesine yükle (sol tık) → yolcu biner → yol, mola → varışta bagajı bölmeden çıkar (R), sahibine ver (E) → rapor → host "Sonraki sefer".
- Bagaj bölmeleri: modeldeki `BayVolume_A/B`. Yerleştirilmiş bagaj ağ üzerinde park edilir (yeraltı, donuk); her peer bölmede yerel bir kopya (`StowedBag`) gösterir. Bölme ızgarası yer durumu bu replike durumdan kurulur.
- Kariyer: `CareerProgress` (PlayerPrefs; para, XP, seviye). Her seviye 1 yetenek puanı verir. `Skills` gerçek etkiler taşır (id'ler `srv_*`, `bag_*`, `road_*`). Sunucu kurallarında host'un yetenekleri geçerlidir.
- Test yöntemi: geçici bir editör script'i play mode'a girip host başlatır, seferi kodla oynatır (`EditorApplication.EnterPlaymode`). Projede Enter Play Mode Options açık (domain reload yok), bu yüzden hook `Run` içinde de kaydedilmeli.

### Durak ve yanaşma (2026-09-29, batch testiyle doğrulandı)

- Durak modeli: `Assets/Models/stops/BusStop.glb`. Sahne kurulumu bunu `Assets/Prefabs/BusStop.prefab`'a çevirir: malzemeler `Assets/Materials/Stop`'a gider, katı parçalara BoxCollider eklenir. Model yoksa placeholder şekiller kullanılır.
- Yanaşma otobüs merkezine göre değil, ön kapıya göre yapılır. `BusInterior.FrontDoorWorld` modelden ölçülür: merkezin 5.71 m önü, 1.28 m sağı, yer seviyesi. Bu nokta durağın `Point_BusDoor`'u ile hizalanır.
  - Otogarda durak, `Point_BusDoor` ön kapıya denk gelecek şekilde konur.
  - Yoldaki duraklar ön kapı hattının 250 m ilerisine ve 2.5 m sağına konur.
- Varış şartı: ön kapı ile işaret arası yol boyunca ≤ 2 m, yanal ≤ 1.5 m; otobüs durmuş ve kapılar açık. Değilse ipucu anonsu yapılır, HUD mesafeyi gösterir. Yolda sarı bir çizgi kapı noktasını işaretler.
- Yolcular otogarda `Point_Waiting_*` noktalarında bekler; tabela yazısı `Point_SignText`'e gelir.
- Yolcular hâlâ orta kapıdan biner. Orta kapı, ön kapının 6.35 m gerisinde, peronun ucunda kalır.

### Rigged insan figürü (2026-10-01, model geldi, batch kurulum + probe ile doğrulandı, oyunda test edilmedi)

- HumanRigged.glb glTFast ile içe aktarılır (`animationMethod: 2`, Mecanim/Generic). Humanoid avatar yok; kemik adları Mecanim standardında değil, Generic kalmalı. Probe: Sit'te kalça 0.85 m, CrouchIdle'da 0.55 m.
- Şoför: sürerken `PlayerController.UpdateFigurePose` figürü (visualBody) 0.85 m aşağı alır ve oturtur (her peer'de, `Vehicle.DriverClientId`). Kamera oyuncu kökünde kaldığı için bakış açısı değişmez.

- `Assets/Models/people/HumanRigged.glb` varsa `BuildHumanoid` onu kurar (`BuildRiggedHuman`); yoksa eski parçalı Human.glb ve `HumanoidLimbAnimator` kullanılır.
- Model: tek iskelet ve skinned mesh'ler. Varyant obje adları ve materyal adları Human.glb ile aynıdır, bu yüzden `HumanAppearance` değişmeden çalışır.
- Klipler (glTFast Mecanim, hepsi loop): Idle, Walk, Run, TurnLeft, TurnRight, Jump, Fall, CrouchIdle, CrouchWalk, Sit, Carry. `Armature|Idle` gibi önekler atılır. Eksik klip uyarı olarak loglanır.
- `HumanAnimator` klipleri Playables mixer'la, Animator controller olmadan oynatır.
  - Hız, dikey hız ve dönüş, figürün bulunduğu parent uzayında ölçülür (otobüste ayakta durmak yürüme sayılmaz).
  - Yürüme ve koşma hızla harmanlanır, klip hızı yer hızına göre ayarlanır.
  - Jump tek sefer oynar, son karede durur.
  - Carry, sadece kollarda bir üst katmandır (AvatarMask: adında Shoulder, Arm veya Hand geçen kemikler).
- Oyuncu: eğilmede figür ölçeklenmez, CrouchIdle/CrouchWalk oynar. Elde bir şey varsa Carry, direksiyondaysa Sit (`Vehicle.DriverClientId`).
- Yolcu: oturma `Passenger.ApplySeated` üzerinden gelir.
- Sit klibinde Hips kemiği 0.85 m'de kalır: koltuğa yerleştirme `seat - up * 0.85` ile yapılır.

### İnsan figürü (2026-09-29, batch testiyle doğrulandı)

- Model: `Assets/Models/people/Human.glb`. Parçalı yapıda: armature yok, parçalar pivot Empty'lerine bağlı.
  - Boy 1.75 m, kalça pivotu 0.85 m (`Passenger.HipHeight`), diz 0.47 m, genişlik 0.46 m.
  - Ölçek 1; model koltuğa zaten sığdığı için daraltma yok. Malzemeler `Assets/Materials/People`'a kopyalanır.
- `PlayerSceneSetup.BuildHumanoid` hem oyuncu hem NPC figürünü kurar. Model yoksa eski kapsül figür kullanılır.
- `HumanoidLimbAnimator`:
  - Yürürken arkadaki bacağın dizi bükülür.
  - Otururken kalça -90°, diz +90°, kollar 25° öne. Bacak kısaltma artık sadece dizsiz figürde var.
- `HumanAppearance.Apply(seed, conductor)`: varyant parçaları açıp kapatır, ten, saç ve giysi renklerini MaterialPropertyBlock ile boyar.
  - Çift seed kadın, tek seed erkek görünüş verir.
  - Yolcu seed'i `Passenger.appearanceSeed` NetworkVariable'ında tutulur, her sefer yenilenir. İsim, görünüşe uygun listeden seçilir.
  - Muavin: yelek ve kravat, seed `OwnerClientId`'den türetilir.
- NPC'ler engele takılınca (0.6 sn'de 0.25 m'den az ilerleme) 0.8 sn yana adım atar (`NpcFollower.AvoidObstacles`). Duraktaki saksılar yürüme yolunu kesiyordu.
- Oturuşta ayaklar zeminden 0.18 m yukarıda kalıyor: koltuk minderi zeminden 0.61 m yüksek, baldır 0.47 m.

### İkram deposu ve tezgâh stoğu (2026-10-01, batch kurulum + probe ile doğrulandı, oyunda test edilmedi)

- `RefreshmentStock` iki katmanlıdır.
  - Tezgâh: her türden 3 adet (`counterCapacity`). `CounterShelf` "Items" altındaki ilk N objeyi gösterir: 3 su, birini alınca 2.
  - Depo: çay 10, su 8, kolonya 12, kek 6, meyve suyu 6, soda 6.
- Depo dolabı (`RefreshmentDepot`): orta kapıdan girerken solda, basamak boşluğunun arka duvarında, galley'nin altında.
  - Ağız bus local (1.13, 0.70, 0.65), -X'e (basamaklara) bakar. Boyut 0.60 × 0.80 × 0.64; tepesi galley zemin plakasının (y 1.53) altında kalır.
  - Probe: 3. basamaktan ağzın 0.85–1.30 m'si hedeflenebilir.
- Akış:
  1. Depoda E, elde `DrinkType.CounterRefill` ("İkram kasası") verir.
  2. Tezgâhta E: her tür tezgâh kapasitesine kadar depodan doldurulur.
  3. Marketten alınan koli (`Supplies`) depoda E ile depoyu doldurur; maliyet `supplyCosts`'a yazılır.
- Modeller geldi ve bağlandı (batch probe; yoksa placeholder kullanılır):
  - `Assets/Models/equipments/RefreshmentDepot.glb`: ağız Blender -Y, orijin ağzın alt ortası. Varsa `Point_SignText`'e "İKRAM DEPOSU" yazılır.
  - `Assets/Models/equipments/DepotCrate.glb`: elde gerçek boyutunda tutulur (0.164 m).

### Mola tesisi marketi ve ikram stoğu (2026-10-01, derlendi + batch kurulum/probe, oyunda test edilmedi)

- `RefreshmentStock` (Bus üzerinde, `NetworkList<byte>`) her ikramın stoğunu tutar: çay 10, su 8, kolonya 12, kek 6, meyve suyu 6, soda 6.
  - İlk seferde dolu başlar, seferler arası stok kalır.
  - Tezgâhtan her alış 1 düşer. Biten ikram alınamaz. 2 kalınca ve bitince herkese uyarı gider.
- Mola tesisinde `MarketStand` bulunur. `TripManager.BuildMarketStand`, rest stop görseliyle birlikte kurar.
  - Konum: stop space (2.7, 0.18, 14.2), kapıyla çay bahçesi arası. Probe ile çakışma yok.
  - Kökü TripManager'ın altına bağlıdır, çünkü Interactable bir NetworkObject ister.
- Akış:
  - E ile marketten `DrinkType.Supplies` ("ikram kolisi") alınır. Elde taşınır, yolcuya verilemez (`IsServable`).
  - (Güncel: koli artık depoya boşaltılır, bkz. İkram deposu.) Tezgâhta E: tüm stok dolar. Eklenen birim × fiyat (çay 4, su 6, kolonya 2, kek 12, meyve suyu 10, soda 10 TL), raporda "İkram alımı" satırına gider (`supplyCosts`).
- Molaya varınca stok %70'in altındaysa hatırlatma yapılır.
- Modeller geldi ve bağlandı (batch probe ile doğrulandı; yoksa placeholder kullanılır):
  - `Assets/Models/stops/MarketStand.glb`: müşteri tarafı Blender +Y. Varsa `Point_SignText`'e "MARKET" yazılır.
  - `Assets/Models/equipments/SupplyCrate.glb`: elde 0.22 m yüksekliğe ölçeklenir.

### Takograf (2026-10-01, derlendi + batch kurulum/probe, oyunda test edilmedi)

- `Tachograph` (Bus üzerinde, NetworkBehaviour, sunucu hesaplar) AB/AETR kurallarını uygular, hızlandırılmış saatle: `gameHourSeconds` = 80 sn, 1 takograf saati.
  - Kesintisiz sürüş en fazla 4.5 sa. Ardından 45 dk mola; 15 + 30 dk olarak bölünebilir (bu sırayla).
  - Günlük sürüş en fazla 9 sa. Her yeni sefer (`StartTrip`) günlük dinlenme sayılır: `ServerNewDay`.
- Modlar:
  - Sürüş: otobüs hareket ediyor.
  - Mola: duruyor ve şoför koltuğu boş (motor kapalı).
  - Diğer iş: duruyor ama şoför koltukta. Sürüşe eklenmez, mola da sayılmaz.
- Sınır aşımı "cezalanmamış dakika" olarak birikir. 5 dk'yı geçince `HasViolation` olur ve polis çevirmesi kurulur. Polis her kontrolde takografı okur (`ServerFine`):
  - Kesintisiz aşım: 400 TL + her başlayan yarım saat için 100 TL.
  - Günlük aşım: 600 TL + her başlayan yarım saat için 100 TL.
  - Çevirmeden kaçarsan 2 katı.
- Raporda `tachoViolations` ve `tachoFines` görünür. Şoför HUD'unda takograf satırı var.
- Panel cihazı: direksiyonun 0.7 m sağında, orta konsolun üstünde (panel BoxCollider'larından hesaplanır; üst üste binenlerde en yüksek yüzey), şoföre dönük. `Assets/Models/equipments/Tachograph.glb` varsa o kullanılır, `Point_Display`'e ekran yazısı gelir. Yoksa siyah kutu.

### Radar ve polis çevirmesi (2026-10-01, derlendi, oyunda test edilmedi)

- Kullanıcı isteği: radar cezayı doğrudan kesmez. İhlal `pendingFine` olarak tutulur.
- Radardan 200 m sonra, bir sonraki durağa önce yer varsa sağ bankete bir polis çevirmesi kurulur: 500 m ileride, araç yol kenarından 1.5 m dışarıda. Yer yoksa sonraki etapta kurulur; sefer biterse ceza düşer.
- Ön kapı `Point_BusStop`'a ±8 m (yol boyu) / 3 m (yan) yakınken 4 sn durursan ceza yazılır.
- Durmadan 30 m geçersen ceza 2 katına çıkar, üstüne 500 TL kaçma cezası eklenir. Raporda `policeEvasions` görünür.
- Çevirme varken yeni radar kurulmaz.
- Model: `Assets/Models/environment/PoliceCheckpoint.glb` (kurulum atar, batch probe ile doğrulandı). Yoksa placeholder kullanılır. Işıklar glTFast `emissiveFactor` ile yanıp söner; levha yazısı `Point_SignText`.
  - Eksenler (Unity): +Z trafik yönü, +X yoldan dışarı, orijin polis aracı.
  - Blender karşılığı: trafik -Y yönüne akar, yol +X tarafında.
  - `Light_*` malzemeleri yanıp söner.

### Dış kapaklar ve motor arızası (2026-10-02, batch play-mode testiyle doğrulandı; otobüs modeli revizyonu bekleniyor)

- Bagaj kapakları artık yolcu kapılarıyla (F) açılmaz. `BusInterior.bayDoors` boş bırakılır.
- `BusHatches` (Bus üzerinde): `BayDoor_*` ve `EngineHatch` kapaklarını `openMask` (ushort) ile ayrı ayrı tutar.
  - Plug hareketi: 5 cm dışarı, sonra yüksekliğin %95'i kadar yukarı, 1.1 sn. Dışarı yönü yan kapaklarda yerel ±Z, arka kapakta +X.
  - Her kapağın üstünde kapakla birlikte hareket eden `HatchTrigger` (`BusHatch`, E) var.
  - Eşleşme: L1/R1 → bölme 0, L2/R2 → bölme 1, L3/R3 → "Servis" (bölme yok).
- Bagaj yerleştirme ve çıkarma (R) sadece o bölmenin kapağı açıkken yapılır. Kapalıysa "Bagaj kapağı kapalı" ipucu çıkar.
- `BusEngine`:
  - Aşınma: 120 km'de %100; 1900 rpm üstü ve ağır yük aşınmayı artırır.
  - Arıza ihtimali km başına yeni motorda 0.0005, tamamen aşınmışta 0.12.
  - Arızalar: LowPower (gaz ×0.45, 45 km/h sınır) ve Stalled (drivetrain çalışmaz, `EngineRunning` false).
  - Onarım: `EngineAccess` trigger'ı sadece motor kapağı açıkken aktif olur; otobüs durmalı.
    - Arıza onarımı 20 sn; ücret LowPower 300 TL, Stalled 500 TL.
    - Arıza yokken bakım 12 sn, 350 TL; motor %100'e döner.
  - Raporda `repairCosts` görünür. HUD'da motor ışığı ve TripHud satırı var.
- Model revize edildi (`Bus_Big.glb`): arka alt kısımda `Engine_Bay` bölmesi ve motor parçaları var (`Engine_Block`, `Engine_Turbo`, `Engine_Radiator`, `Engine_Belts` vb.). Hepsi `Bus_Coach_HD` altında; kapak `EngineHatch`. `EngineAccess` kutusu, `Engine_Bay` hariç `Engine_*` parçalarını kapsar. Model yoksa arka alta geçici panel konur. Batch probe ile doğrulandı: kapak 5,7 cm dışarı ve 1,12 m yukarı kayıyor, açıkken nişan `EngineAccess`'e geliyor, motor işi başlıyor, bagaj kapakları çalışıyor.

### Hatlar ve ilerleme, büyük otogar (2026-10-02, batch play-mode ile doğrulandı; BusTerminal.glb bağlandı)

- Her sefer `TripManager.lines`'tan bir hattı işler ve hep Ankara otogarından (rota başı, `RoadGenerator.StartDistance`) başlar. Seferler arası "gün" geçer.
  - Otobüs başa taşınır: `ServerResetUnderBus(toStart)`. Otobüsü bir istemci sürüyorsa `PlaceBusOwnerRpc` ile taşınır.
  - Dışarıdaki oyuncular `PlayerController.TeleportOwnerRpc` ile taşınır.
  - Boarding, otobüs başa varınca (`startPending`, en fazla 3 sn) `BeginBoarding` ile kurulur.
- Hatlar (rota mesafesi, mola, bilet, açılış seviyesi):

  | Hat | Mesafe | Mola | Bilet | Seviye |
  |---|---|---|---|---|
  | Mamak | 8 km | yok | 250 TL | 1 |
  | Hasanoğlan | 30 km | 16.5 km | 400 TL | 2 |
  | Elmadağ | 38 km | 20 km | 500 TL | 4 |
  | Kırıkkale | 73.5 km | 40 km | 800 TL | 6 |

  - Molasız hatta kalkışta doğrudan ToDestination'a geçilir.
  - Kilit, host'un `CareerProgress.Level`'ına göredir.
- Rapor ekranı: host hat butonuyla açık hatlar arasında geçer, `RequestNextTrip(line)` ile seçer. Raporda kilitli hatlar açılış seviyeleriyle listelenir.
- Büyük otogar: `Assets/Models/stops/BusTerminal.glb` → `Assets/Prefabs/BusTerminal.prefab`.
  - Katı parçalar: Ground, Platform, Building, Column, ParkedBus, Kiosk, Wall. Building, Wall ve Platform parça parça kutulanır.
  - Terminal ve Destination durakları bunu kullanır; yoksa otobüs durağı kullanılır.
  - İşaretler: `Point_BusDoor`, `Point_SignText` (büyük yazı, 0.14), `Point_Waiting_*`, `Point_TireShop`.
- Durak görselinin kapladığı alandaki rota binaları gizlenir: `RouteBuildings.ClearArea`.
- Probe sonucu:
  - Otogar 160 × 90 m, 26 bin üçgen, 209 collider.
  - Kapı işareti otobüsün ön kapısına 1 cm.
  - Yolcular ön peronda bekliyor.
  - Tamirhane `Point_TireShop`'ta (terminal space -62, 0, 14).
  - Altında kalan 14 bina gizleniyor.

### Lastikler (2026-10-02, batch play-mode testiyle doğrulandı; 3 model bağlandı)

- `TireSystem` (Bus üzerinde, sunucu hesaplar):
  - Her tekerlek kullanıldıkça aşınır: 40 km'de %100, hız ve yükle artar.
  - Km başına patlama ihtimali yeni lastikte 0.0008, tamamen aşınmışta 0.3'tür (aşınmanın küpüyle büyür). 80 km/h'de ×1, hızın karesiyle artar.
  - Aşınma, `NetworkList<byte>` ile yüzde olarak paylaşılır; patlaklar `flats` bit maskesiyle.
- Patlak lastik (`VehicleWheel.IsFlat`, değeri `Vehicle` her adımda aktarır):
  - Yuvarlanma yarıçapı ×0.75, tutuş ×0.45, 2.5 m/s² sürüklenme (o tarafa çeker).
  - `Vehicle.TopSpeed` 25 km/h'ye düşer.
  - Patlama sesi ve tekerlek turuna göre çalan "lap lap" sesi prosedüreldir.
- Yol yardımı:
  1. Otobüsteki biri L'ye basar.
  2. 60 sn sonra lastikçi gelir; otobüs duruyorsa servis aracı arkasına park eder (yoksa "durdur" uyarısı verir).
  3. Tamirci patlak tekerleğin yanına geçer; otobüs dururken 25 sn çalışır, hareket edince iş durur.
  4. Ücret: 400 TL + lastik başına 200 TL.
- Otogar tamirhanesi (`TireShop`): Terminal ve Destination duraklarında `BuildTireShop` ile kurulur.
  - Konum: platformun ötesinde, otobüsün önünde. Altında rota zemini olan ilk aday nokta seçilir; altına her durumda beton plaka konur, çünkü şehirde zemin boşlukları var.
  - Yalnızca %25'ten fazla aşınmış ve patlak lastikleri değiştirir: lastik başına 120 TL.
- Raporda `tireCosts` görünür. TripHud'da patlak ve servis satırı, şoför HUD'unda aşınma göstergesi var.
- Not: `TripManager.Ground` zemin bulamazsa artık sorulan noktanın yüksekliğini döndürür (önceden y = 0 döndürüyordu).
- Modeller (yoksa placeholder kullanılır):
  - `Assets/Models/stops/TireShop.glb`: tabela yazısı, `Sign_Yellow` parçasının önüne yazılır.
  - `Assets/Models/vehicles/ServiceVan.glb`
  - `Assets/Models/people/TireMechanic.glb`

### Trafik (2026-10-02, batch play-mode testiyle doğrulandı; 10 araç modeli bağlandı)

- `TrafficManager` sahnedeki "Traffic" NetworkObject'idir. Sunucu sürer; `NetworkList<Car>` (model, renk, yön, rota mesafesi, yanal, hız) 5 Hz ile gönderilir, her peer arada kendisi ilerletir.
- Şeritler (bizim yolun merkezine göre): bizim yön +3 (yavaş) / -3 (hızlı); karşı yön -17 (hızlı) / -23 (yavaş).
- Otobüsün çevresinde 24 araç bulunur: önde 1.5 km, arkada 0.7 km.
  - Otobüse 400 m'den ve dünyada 150 m'den yakın doğmaz.
  - Karşıdan gelenler otobüsü 300 m geçince silinir.
  - 40 sn'den uzun duran araç silinir.
- Sürüş:
  - Takip mesafesi 6 m + 1.6 sn.
  - Yavaşa takılan araç hızlı şeride geçer, yol boşalınca geri döner; kamyonlar hep sağa döner.
  - Hızlar: şehirde (ilk 16 km) 40–60 km/h; yolda yavaş şeritte 80–97, hızlı şeritte 100–122, kamyonlar 70–85.
- Otobüs iki şekilde engeldir:
  - Rota mesafesine göre, şeridindeyse.
  - Dünyadaki gövdesine göre: `BusInTheWay` her aracın 30 m ilerisine bakar. Rota şehirde kendi üstünden döner; km 0.04'te park eden otobüs km ~0.72'deki yolun üstünde durur.
- Araçlar kinematik Rigidbody + BoxCollider'dır. Yeni doğan araç ışınlanır, `MovePosition` ile sürülmez. Eski bir hata: orijinden süpürülen gövde otobüsü itiyordu.
- Testte (otobüs park halinde ve 72 km/h'de giderken): otobüs itilmiyor, araçlar iç içe geçmiyor, pencere otobüsle kayıyor.
- Modeller: `Assets/Models/vehicles/traffic/Traffic_{Hatchback,Sedan,Wagon,SUV,Taxi,Van,Pickup,Minibus,BoxTruck,Semi}.glb`.
  - Ön +Z (Blender -Y), orijin alt merkez.
  - `Wheel_*` parçaları döner. glTFast lastik ve jantı aynı adlı alt objelere böler, bu yüzden sadece en üstteki `Wheel_*` döndürülür. Yarıçap modelden okunur.
  - `Car_Paint` materyali boyanır, taksi sarı.
  - Model yoksa placeholder kutular kullanılır.

### Rota binaları (2026-10-01, batch kurulum + probe ile doğrulandı, oyunda görülmedi)

- Rotanın "Buildings" mesh'i 903 düz kutu. glTFast bunu materyale göre alt objelere böler: çatılar "Buildings"te, duvarlar `Buildings_1…7`'de.
  - Kat yüksekliği 3.1 m; duvar yükseklikleri 3.5 / 6.6 / 9.7 / 12.8 / 15.9 m…
  - Tipik taban 22 × 15 m. %77'si ilk 10 km'de (Ankara).
- `SetupRouteBuildings` kutuları birleşik parçalara ayırır; her biri için en küçük dikdörtgeni (1° tarama), tabanı, duvar yüksekliğini ve türünü bulur.
  - Model seçimi kat sayısına, sanayide alana göredir; cami ayrıdır.
  - Uzun ve derin parseller kopyalarla döşenir: ölçek 0.5–2.
  - Ön cephe (model +Z) en yakın yol noktasına döner. Duvar rengi `Bld_Wall` materyaline, glTFast `baseColorFactor` ile verilir.
  - Yol bandına (-29.5…+10.3 m) taşan kopya atlanır.
  - Eski kutular gizlenir; hiç yerleşim yoksa kutular kalır.
- `RouteBuildings` (rota kökünün altında) yerleşimleri tutar ve Awake'te oluşturur. LODGroup, ekranda %1.2'nin altında kalan binaları çizmez. Q ile rotayla birlikte gizlenir.
- Sonuç: 903 kutu → 2.041 model, 9'u yol üstünde olduğu için atlandı.
- Modeller: `Assets/Models/environment/buildings/Bld_*.glb`, 10 adet.
  - Ön cephe Blender -Y, orijin taban merkezi.
  - Boyutlar `BuildingModelSizes` tablosundadır.

### Sabit rota: Ankara – Kırıkkale (2026-09-29, batch kurulum + collider probe ile doğrulandı, oyunda sürülmedi)

- Yol üretimi tamamen kapalı: `RoadGenerator.generateRoad = false`, RoadModules prefab'ı artık kurulmuyor (kod duruyor). Rota okunamazsa otobüsün yolu olmaz, `[Route]` hatası loglanır; üretime geri dönülmez.
- Batch kurulum logu: `[Route] 9327 points, 74,5 km, carriageway 12,0 m, 10 colliders, bus at (-15.94, 0.41, 36.85)`. Probe: km 1/10/30/50/70/74.4'te aşağı ışın Road_Asphalt'a çarpıyor, yükseklik merkez çizgisiyle aynı.

- Kullanıcı isteği: yol üretimi askıda. Yerine `Assets/Models/environment/AnkaraKirikkale_Road.glb` kullanılır.
  - Rota 74.4 km. Mareşal Fevzi Çakmak Cd. (km 0, orijin) → Kırıkkale 736. Sokak.
  - Yaklaşık 26 bin node: bölünmüş yol, binalar, benzinlikler, duraklar, ağaçlar, km taşları ve navigasyon işaretleri (`00.35km_roundabout_...`).
- Enine kesit (Road_Asphalt merkezine göre, sağ +):
  - Bizim yön 12 m (±6).
  - Sağ banket 6–8.5, sağ bariyer 9.3.
  - Orta refüj -8…-12, beton bariyer -10.
  - Karşı yön -14…-26.
  - Zemin ±100 m.
- `PlayerSceneSetup.SetupFixedRoute`:
  - Modeli prefab instance olarak `Route_AnkaraKirikkale` adıyla koyar.
  - Yol, banket, refüj, bariyer ve zemin parçalarına MeshCollider ekler. Kenar bariyerleri görseldir, çünkü duraklar sağ banketin üstüne kurulur.
  - Road_Asphalt vertex'lerinden merkez çizgisini çıkarır: kesit başına kenar çifti, tekrarlar atılır.
  - Otobüsü km 0.04'te sağ şeride koyar. 250 m'lik zemin düzlemi silinir.
- `RoadGenerator` sabit rota modu (`fixedRoute` doluysa):
  - Üretim ve inşa kapalıdır.
  - `ProgressAlong`, `SampleAhead` ve `RecoverIfFallen` rotadan yanıtlar. Arama son noktanın ±150 düğüm çevresinde yapılır, yükseklik farkı cezalıdır (üst geçitler için).
  - `ServerResetUnderBus` otobüsü bulunduğu yerde şeride hizalar. Rotadan uzaksa ya da sona 4 km'den az kaldıysa başa alır.
  - Düşme eşiği: yolun 8 m altı.
- Bilinen risk: orijinden 58 km'ye kadar gidilir. Float hassasiyeti ~4 mm'ye düşer; titreme olursa floating origin gerekir.

### Yol ve yol kenarı (2026-09-29, batch testiyle doğrulandı)

- `RoadGenerator` artık bir NetworkBehaviour. Yolu sunucu kurar: 8 m aralıklı düğümler, 600 m ileri, 150 m geri, en fazla 1.5°/düğüm hafif rastgele kıvrım.
  - Düğümler `NetworkList` ile tüm peer'lara dağıtılır; her peer aynı yolu ve aynı dekorları kurar (dekor yerleşimi düğüm indeksinin hash'iyle belirlenir).
  - Otobüs yolu takip etmek zorunda. Yoldan 60 m uzaklaşırsa yol otobüsün altından yeniden kurulur.
- Yol 12 m genişliğinde, trafik sağdan. Otobüs sağ şeritte, merkez çizgisinden yaklaşık 4.5 m sağda.
  - Her sefer başında yol, otobüsün sağ yanı kaldırıma 0.2 m kalacak şekilde otobüsün altından yeniden kurulur.
  - Yolun iki yanında 120 m çim şerit var, yere collider'lı.
  - Kenar çizgisi ve kesikli orta çizgi mesh olarak üretilir.
- Dekorlar: `Assets/Models/environment/RoadsideProps.glb` → `Assets/Prefabs/RoadsideProps.prefab` (malzemeler `Assets/Materials/Environment`). Dekorların collider'ı yok.
  - Düzen: 200 m'lik bloklar halinde bariyer ya da kenar direği, ara sıra lamba; tarlada ağaç, çalı ve kaya.
  - Her km'de kilometre taşı. Düğüm indeksi 150'ye bölümünden 75 kalan düğümlerde varış şehri ve kalan km'yi gösteren yön tabelası; sadece sürüş fazlarında kurulur.
  - Durak konunca çevresindeki yol parçaları yeniden kurulur ve durağın 25 m çevresinde sağ taraf boş kalır.
- Duraklar ve radar yolun sağ kenarına yerleşir (`RoadGenerator.SampleAhead`). Radar tabelası `Prop_SpeedSign`.
- Hata düzeltmesi: mola tesisi varışta kayboluyordu (`Arrive` durak kaydını siliyordu). Artık durak kalkışta (`Depart`) siliniyor.

### Mola tesisi modeli ve yoldan düşme (2026-09-29, batch testiyle doğrulandı)

- Mola tesisi: `Assets/Models/stops/RestStop.glb` → `Assets/Prefabs/RestStop.prefab`. `TripManager.restStopModel` alanına bağlı.
  - Aynı `Point_BusDoor` kuralı geçerli.
  - Molada yolcular `Point_Stroll_*` noktalarına dağılır (1 m saçılmayla).
  - "MOLA TESİSİ" yazısı pylon'a (`Point_SignText`, +X'e bakar) ve cepheye (`Point_FacadeText`) yazılır.
  - Collider: Platform, Plaza ve Pylon tek kutu; Building ve WC mesh parçası başına kutu (saçak altı açık kalsın diye). Çay bahçesi ve banklar collider'sız.
  - Tesisin çevresinde 35 m yarıçapta, yoldan 38 m içeriye kadar dekor konmaz.
- Yoldan düşme:
  - Eski yol 12 m'ydi ve zemin düzlemi dışında boşluk vardı.
  - Yeni yolda parça collider'ları komşularına 5 m taşıyor; kıvrımlarda çim kenarında açılan kama boşlukları kapandı.
  - Güvenlik ağı: simüle eden peer'da otobüs y < -3 olursa yolun en yakın noktasına, sağ şeride geri konur (`RoadGenerator.RecoverIfFallen`).
  - Test: 120 km/h'de 25 sn sağa sola manevra, düşme yok.

### Yol modülleri (2026-09-29, batch testiyle doğrulandı)

- Model: `Assets/Models/environment/RoadModules.glb` → `Assets/Prefabs/RoadModules.prefab`. Mesh'ler `Assets/Prefabs/RoadModuleMeshes/`'e okunabilir kopya olarak kaydedilir, çünkü vertex'ler çalışma anında okunuyor.
- Modüller 8 m uzunluğunda. Modül uzayında yol boyu -X, sağ taraf +Z.
- `RoadGenerator.AddModule` vertex'leri iki düğüm arasında büker: t = -x/8 ile düğümler arası lerp, yanal ofset sağ vektörlerin lerp'i boyunca; yükseklik +0.02 m.
- glTFast bir modülü malzeme başına ayrı alt objelere böler. `ReadModule` hepsini tek mesh'te birleştirir; her malzeme ayrı submesh olur.
- Seçim:
  - Durak önünde (bus stop ±9 m, mola ±17 m) `Road_BusStop`.
  - 200 m'lik blokların %25'i `Road_NoPassing`.
  - Parçaların %12'si `Road_Patched`, gerisi `Road_Straight`.
- Collider'lar değişmedi: kodla üretilen düz kutular. Kodla üretilen yol mesh'leri `Road:` önekiyle adlandırılır ve parça silinince onlar da silinir.

## Denenip başarısız olanlar ve düzeltmeleri

| Sorun | Sebep / Düzeltme |
|---|---|
| `Text.richText` derlenmedi | Doğru property `supportRichText`. |
| Koltuklar yanlış yere geldi | Kullanıcı node isimlerini değiştirmiş veya birleştirmişti. İsim + konum tespitine ve koridordan bölmeye geçildi. |
| Otobüs pembe görünüyor | Sahne eskiydi ve materyaller dışarıdaydı. Sahne yeniden kuruldu, materyaller projeye alındı (`Assets/Materials/Bus`). |
| Oyuncu koridora sığmıyor | CC ve figür küçültüldü. |
| Merdiven çıkılamıyor | Görünmez rampalar eklendi; slope 60, step 0.45. |
| NPC'ler otobüsün etrafından dolaşıyor veya gövdeye giriyor | `BusInterior.RouteAround` eklendi (görünürlük grafı + Liang–Barsky). |
| Otomatik vites kalkışta küçük vitese atıyor | Otomatik mod başlangıç vitesinin altına inmiyor. |
| Motor loop'unda tık sesi | Darbeler yarım aralık kaydırıldı, 1 ms attack eklendi. |
| TripManager derlenmedi | `unchecked` C# anahtar kelimesi. Değişken adı `uncheckedTickets` yapıldı. |
| Kapı açıkken de geçilemiyor | DoorPanel collider'ı iki kez ekleniyordu; genel döngüden çıkarıldı. |
| Yeni modelde `Body.001` sıfır kalınlıkta, geçişi kapatan collider oluyordu | Artık kapı kanadı olarak işleniyor. |

## Mevcut durum

### Commit'lenmiş ve batch testte doğrulanmış (`a1c9147`)

- Yolculuk döngüsü: `TripManager` / `TripHud`.
- İçinde yürünebilen otobüs.
- 12 vitesli şanzıman ve motor sesi.
- Kapı interlock'u. Kapı kapalıyken geçilemiyor, açıkken geçilebiliyor.
- Her yolcuya farklı bilet koltuğu atanıyor.

### Yazılmış ama henüz derlenip test edilmemiş

Unity açıktı, o yüzden derlenemedi.

- `Assets/Scripts/ModelFit.cs` (yeni): modeli verilen yüksekliğe sığdırır, collider'larını siler.
- `Assets/Scripts/Refreshments/DrinkProps.cs`, `DrinkVisual.cs` (yeni): bardak (sıvı diski doluluğa göre iner/çıkar) ve kolonya şişesi.
- `ProceduralAudio.AirHiss` (yeni).
- `BusInterior.cs`: kayar kapı animasyonu (önce dışarı, sonra yana) ve kapı tıslaması (`ApplyDoors`, `PrepareDoors`, `PoseDoors`).
- `PlayerSceneSetup.cs`:
  - `DoorLeafFor` ile modelden kapı kanadı tespiti.
  - `CreateDispenser`: tezgâh, kettle modeli, bardaklar, sürahi ve şişeler.
  - `SetupDrinkProps`.
- `PlayerController.cs`: eldeki içecek `DrinkVisual` ile yeniden kuruluyor. Doluluk `UpdateCupVisual` ile gösteriliyor.
- `HumanoidLimbAnimator.cs`: oturma ve kalkma 0.45 saniyede yumuşak geçiyor; kol sallanması da yumuşatıldı.

### Yeni otobüs modeline uyarlama (derlendi, sahnede test edilmedi)

- `PlayerSceneSetup.cs` yeni modele göre yeniden yazıldı (yukarıya bakın). Unity açık olduğu için batch'te çalıştırılamadı; editör script'leri Unity DLL'lerine karşı ayrı derlendi, hata yok.
- Kurulum sonrası konsolda `[BusInterior] 32 seats ... 2 doors ... galley found` satırını kontrol et.

## Sıradaki adımlar

Kullanıcının son isteği: "kalanları da yap".

1. ~~Kafaya göz~~ — İnsan modeli geldi, artık gerekmiyor.
2. **Passenger.cs**:
   - Koltuğa yumuşak yerleşme: koltuk değişince başlangıç pozunu kaydet, LateUpdate'te ~0.6 saniyede koltuk pozuna blend et.
   - Baş takibi: oturan yolcu 3.5 m içindeki muavine başını çevirsin (±70° sınır).
   - İkram edilince:
     - `ServedClientRpc(drink)` ile bardağı `DrinkVisual.Create` kullanarak ele al (local ~(0.12, 1.15, 0.28)).
     - ~5 saniyede bir yudum alsın.
     - Bardak ~20 saniye sonra kalksın (kolonyada ~3 saniye).
3. **Kapı kuyruğu** — `BusInterior`, sunucu tarafı:
   - `JoinDoorQueue` / `LeaveDoorQueue`.
   - `QueueSlotWorld(i) = DoorOutsideWorld + DoorSideWorld * 0.9 * i`.
   - `TryEnter()`: `entryFreeAt = now + 1.6 s`.
   - `NpcFollower`: 7 m içinde kuyruğa girsin, sadece sıradaki ilk kişi binsin. `MarkLeftBehind` kuyruktan çıkarsın.
4. **Aralıklı iniş** — `TripManager`:
   - `BeginRestStop` / `BeginLeaving` çağrılmadan önce follower'ları koltuğun kapıya uzaklığına göre sırala.
   - Her birine i × 1.4 s gecikme ver.
   - `NpcFollower`, Seated durumundayken bekleyen iniş zamanını kontrol etsin.
5. **PlayerController**:
   - Yatay ivme yumuşatması: hızlanma ~25 m/s², yavaşlama ~30 m/s². Adım dökülme eşiğini buna göre gözden geçir.
   - FPS'te hafif head bob.
   - `ApplyCameraMode` / `EnterVehicle` içinde kamera snap yerine hedef konum ve rotasyona lerp.
6. **Derleme ve sahne**:
   - Unity kapalıysa (son kontrolde kapalıydı) batch modda derle ve `SetupPlayer` çalıştır.
   - Log'da `error CS` ara.
   - Yeni modelde doğrula:
     - Kapı kanadı tespiti.
     - Sağ taraftaki yolcu kapısı.
     - Kapıdan geçiş (açık ve kapalı).
     - Tezgâhlar.
7. Geçici probe'u sil, `graphify update .` çalıştır, kullanıcıya Türkçe rapor ver.
8. Commit yalnızca "commit and push" gelirse. Yukarıdaki hariç tutulacak dosyalara dikkat et.

## Faydalı referanslar

- Batch probe ile ölçülen geometri (eski model):
  - Zemin y = 1.9, yer ≈ -0.07.
  - Koridor z ≈ -18.30.
  - 32 koltuk.
- Ses analizi için Python venv (soundfile kurulu): `C:/Users/arda0/AppData/Local/Temp/claude/c--Users-arda0-OneDrive-Masa-st--Muavin-Sim/ec9eb539-baca-41c2-9b32-2ff39dc9e435/scratchpad/venv`.
  - Oturuma özel bir klasör, silinmiş olabilir.
- Önceki konuşmanın tam dökümü: `C:\Users\arda0\.claude\projects\c--Users-arda0-OneDrive-Masa-st--Muavin-Sim\ec9eb539-baca-41c2-9b32-2ff39dc9e435.jsonl`

## Kokpit kamerası ve analog göstergeler
- Sürüş sırasında V tuşu takip kamerası ile kokpit (sürücü gözü, `Point_DriverEye`) arasında geçiş yapar. Yürürken FPS moddaysan sürüşe kokpitte başlarsın. Kokpitte bakış otobüsle birlikte döner (yaw ±160°) ve kendi gövden gizlenir (`PlayerController.ApplyDriveCamera`, LateUpdate).
- `DashboardGauges` (Bus): devir 0-3000, hız 0-160 km/h, turbo 0-3 bar.
  - İbreler 12 yönünde dinlenir (orta değer) ve saat yönünde ±135° tarar.
  - Turbo basıncı devir ve gazdan gecikmeli hesaplanır (spool up 0,9 sn, down 0,35 sn; en fazla 2,4 bar).
  - Motor açılınca ibreler bir kez tam tur atar (self-test).
- Kurulum (`SetupGauges`): modelde `Gauge_Needle_Rpm/Speed/Boost` varsa onları kullanır. Dönüş ekseni, ibrenin en ince ekseni olur (sürücüye bakan yön). Yoksa direksiyonun üstünden görünen yere geçici bir `GaugeCluster` kurar.
- Model geldi: `Gauge_Cluster` ve `Gauge_Needle_*` (`Bus_Big.glb`, `Bus_Coach_HD` altında). Kokpit ekran görüntüsüyle doğrulandı. Model malzemelerinin `emissiveFactor` değeri artık URP `_EmissionColor`'a aktarılıyor (yalnızca yeni oluşturulan .mat dosyalarına).

## Kapak detayları, kapılar, camlar
- `MountHatchDetails` (kurulum): gövde mesh'lerinde olup bir kapağın dış yüzünde duran üçgenleri kapağa taşır. Bunlar bagaj kapaklarındaki turuncu yan lambalar (`Lights_SideMarkers`) ile motor kapağındaki plaka ve stop lambası parçalarıdır. Gövdenin kalan kısmı ve taşınan parçalar `Assets/Models/busses/Generated/BusHatchDetails.asset`'e yazılır ve her kurulumda yeniden üretilir. Detayları zaten kapağın çocuğu olan bir modelde taşınacak bir şey kalmaz.
- Kapı kanatları: genişlik artık otobüsün kendi ekseninde, kanadın tüm parçalarından ölçülüyor. Eski dünya-eksenli ölçüm, otobüs döndürülmüşken ~0,47 m çıkıyordu (gerçek 0,84 m), bu yüzden kapılar yarım açılıyordu. Ön kapı 1,0 kanat genişliği kayar (`frontDoorSlide`), orta kapı 0,95 kayar (`doorSlide`).
- Cam: `Bus_Glass.mat` ilk modelden kalma buzlu beyazdı (%80 opak, pürüzlü, premultiplied, specular iş akışı). `MakeWindowGlass` her kurulumda şu ayarları uygular: (0,13, 0,16, 0,16) renk, alfa 0,25, smoothness 0,95, metallic iş akışı, premultiply kapalı.

## Saat ve hava durumu
- `WorldEnvironment` ("Environment", sahneye yerleştirilmiş NetworkObject) saati ve havayı yönetir.
  - Saat sunucuda ilerler: 80 sn = 1 oyun saati (takografla aynı), başlangıç 09:00. Sunucu her saniye `netHour` yazar; istemciler arada saati kendileri yürütür ve kayarsa düzeltir.
  - `netTimeScale` (x1/x10/x60/dur) ve `netWeather` (Güneşli/Bulutlu/Yağmurlu) senkronize edilir.
- Görüntü her eşte hesaplanır. Hava geçişi 10 sn'de karışır.
  - Güneş: 06:00-20:00 arası yükselip alçalır, alçakken turuncudur; gece yerini mavi ay ışığı alır.
  - Gökyüzü: prosedürel kopya (`Assets/Materials/Environment/Sky.mat`).
  - Ortam ışığı (Trilight) ve doğrusal sis.
  - Kapalı gök: kameraya bağlı, sis renginde, yarı saydam bir kubbe. Prosedürel gökyüzü kalınlaşınca turuncuya döndüğü için bu yol seçildi.
  - Bulutlar: model yoksa küre kümeleri (yer tutucu).
  - Yağmur: dünya uzayında parçacıklar, çarptığı yüzeyde kaybolur (otobüs çatısı kabini kuru tutar). Gece parlaklığı düşer.
  - Yağmur sesi: otobüs içinde boğuk duyulur.
  - Islak yol: Asphalt/Road malzemelerinin kopyalarında smoothness artar, sonra yavaşça kurur.
- `BusExteriorLights`: Lights_Head'deki iki spot far. Motor çalışırken karanlıkta veya yağmurda yanar; lensler de parlar.
- `BusWipers`: yağmurda ve sürücü varken silecekler süpürür. Modelde `Wiper_L`/`Wiper_R` varsa onlar kullanılır; yoksa tek parça `Wipers` mesh'i ikiye bölünür (`Generated/BusWipers.asset`, pivot dış uçta).
- Dev tools (P): hava butonları, saat slider'ı, zaman hızı. Sürüş HUD'unda saat ve hava görünür.
- Modeller geldi ve batch probe ile doğrulandı: `Clouds.glb` (`Cloud_01..06`, model ölçeği 0,7–1,4×) ve `Bus_Big.glb`'de `Wiper_L`/`Wiper_R` (tek parça `Wipers` kaldırıldı, bölme yolu artık kullanılmıyor).

## Turbo ve tork eğrisi
- `VehicleDrivetrain` tork eğrisi OM470 benzeri bir motora göre şekillendirildi: 1100–1400 d/dk'da 1350 Nm plato; güç 1400–1800 arası ~205 kW'ta düz; 1900'den sonra governor düşüşü, 2050'de kesme. Değerler 8 t kütleye göre ölçeklendi (gerçek 2100 Nm / 13 t ile aynı tork/ton).
- Turbo:
  - `BoostBar`, devre bağlı tutulabilen basınca (`boostByRpm`, wastegate 2,5 bar) ve gaza doğru gecikmeyle ilerler. Dolma süresi 800 d/dk'da 1,6 sn, 1600 d/dk'dan sonra 0,45 sn. Yük kalkınca 0,8 sn'de boşalır, yani vites değişiminde yarısı kalır.
  - Tork, havayla sınırlanır: `min(gaz × eğri, eğri × lerp(0,45, 1, basınç/gereken))`.
  - `Vehicle.TurboBoostBar` senkronize edilir. Gösterge ve turbo sesi bunu kullanır.
- Ölçüm (boş, tam gaz): 0–50 km/h ≈ 10 sn, 0–65 km/h ≈ 15 sn. Vites sonrası tork ~850–1080 Nm'den 1200 Nm'ye çıkar.
- Bagaj ve motor kapağı sesi artık tıslama değil, mandal "klonk" sesi (`ProceduralAudio.Clunk`). Hava tıslaması yalnızca vites değişiminde ve yolcu kapılarında var.

## Bagaj bölmeleri düzeltmesi
- Modelde üç bölme var (`BayVolume_A/B/C`), kurulum yalnızca A ve B'yi okuyordu. Arka bölme (C) için ızgara ve duvar açıklığı oluşmuyordu, L3/R3 kapakları da bir bölmeye bağlanmıyordu. Artık üç bölme kuruluyor; kapak eşlemesi 0,1,2,0,1,2.
- Gövde alt plakası (`BottomPlate`, tekerlek merkezi yüksekliğinde) bölme tabanlarının üstündeydi. Alçak bagajlar (küçük çanta 14 cm) plakanın içinde kalıyordu ve nişan ışını önce plakaya çarptığı için R ile çıkarılamıyordu. Plaka artık en alçak bölme tabanının altında.
- Orta kapının merdiveni C bölmesinin kapı tarafına giriyor. `BaggageCompartment.BlockSolidCells`, otobüsün katı collider'larıyla çakışan hücreleri kalıcı olarak kapatıyor (C'de 246 hücre). Bu hücrelere bagaj konmuyor, üstlerine de istiflenmiyor. C'ye sol (L3) kapaktan erişiliyor.
- Yerleştirme sırasında konsolda görülen hata batch testlerinde yeniden üretilemedi (yerleştirme, geri alma ve biniş akışında hata yok).

## Dizel tıkırtısı
- `VehicleEngineAudio`'ya ayrı bir "DieselClatterSound" katmanı eklendi. Motor sesiyle aynı döngü uzunluğunda ve aynı ateşleme zamanlarında çalışır; pitch'i motor sesiyle aynıdır, birlikte başlar.
- Her ateşlemede iki ses var: önce enjektör tıkı (~3 ms önce, 5–9 kHz), sonra yanma vuruntusu (1,8–7,5 kHz çatırtı + 2,35/3,72/5,18/6,6 kHz metalik blok rezonansları). Silindirden silindire hafif farklı.
- Kendi alçak geçiren filtresi 7 kHz; motorun 900–3200 Hz filtresi tıkırtıyı yutmasın diye ayrı.
- Ses düzeyi `clatterVolume` 0,2. Rölantide tam; 900→1900 d/dk arasında %35'e iner; gazla biraz artar.

## Geliştirici menüsü (P)
- P menüsü iki sütunlu; ekranla ölçeklenir (referans 1600×900; sütunlar satır yüksekliklerini LayoutElement'ten alır).
  - Sol sütun "Ayarlar": hassasiyet, ses, FPS, konum, konumu sıfırla, kapat.
  - Sağ sütun "Geliştirici", üç bölüm:
    - **Dünya:** hava, saat, zaman hızı.
    - **Kariyer:** +1.000 / +10.000 / −1.000 TL, seviye +1/−1, kariyeri sıfırla.
    - **Otobüs ve yol:** motoru onar/boz, lastikleri yenile/patlat, ikramları doldur, başlangıca al, takografı sıfırla, polis çevirmesi.
- Kariyer her makinede yereldir (`CareerProgress.DevAddMoney/DevChangeLevel/DevReset`, PlayerPrefs). Seviye değişimi XP'yi o seviyenin başına ayarlar.
- Otobüs ve yol komutları `DevCommands` ile sunucuda çalışır ("Environment" NetworkObject'inde, `RunServerRpc`); sonuç herkese toast olarak gösterilir. Yardımcı metotlar: `BusEngine.ServerDevSetFault`, `TireSystem.ServerDevNewTires/ServerDevBurst`, `TripManager.ServerDevBusToStart/ServerDevPoliceAhead`.
- Dikkat: editörde Play, kullanıcının gerçek kariyer kaydını (PlayerPrefs) kullanır. Test ederken para/seviye butonları kaydı değiştirir.

## Sürüş cilası: sesler, sinyal/korna, retarder, yakıt, gece, ön cam yağmuru
- **Tuşlar (sürerken):** Z/X sol/sağ sinyal, B dörtlü, K korna (basılı), fare tekerleği retarder kademesi (aşağı: artır), J retarder kapat.
  - Durumlar `Vehicle`'da owner-write NetworkVariable: `netSignal`, `netHorn`, `netRetarder`, `netHandbrake`.
  - Sinyal, direksiyon o yöne >12° dönüp <3°'ye gelince kendiliğinden kapanır.
- **BusSignals:**
  - Lambalar `Blinker_FL/RL/SL` (sol) ve `Blinker_FR/RR/SR` (sağ); modelde yoksa köşelere geçici amber lensler konur.
  - Gösterge lambaları `Lamp_Turn_L/R`, `Lamp_Retarder`, `Lamp_Handbrake`, `Lamp_LowFuel` (modelde varsa).
  - Röle tık-tak sesi ve iki tonlu havalı korna.
  - Sunucuda kornaya basılınca `TrafficManager.ServerHonk`: önündeki 60 m içindeki aynı şeritteki araç müsaitse şerit değiştirir ve hızlanır.
- **Durak kuralı (TripManager):**
  - Durağa yanaşırken son 150 m'de sağ sinyal (veya dörtlü), kalkarken sol sinyal beklenir.
  - Verilmezse yolcular −6 memnuniyet alır, duyuru yapılır, rapora "Sinyalsiz durak manevrası" yazılır.
- **Retarder (Vehicle):**
  - 5 kademe; şanzıman üzerinden en fazla 11 kN, güç sınırı 220 kW, 20 km/h altında söner. Gaz basılıyken devre dışı, sabitleyiciyi kapatır.
  - Ölçüm (45 km/h, 1,5 sn): serbest −1,5 km/h, kademe 5 −8,2 km/h.
- **BusRoadAudio:** lastik uğultusu, ıslak yol sıçrama sesi (`WorldEnvironment.Wetness`), rüzgâr (hızın karesiyle), retarder uğultusu. Hava freni sertçe tutulup bırakılınca "pşşt"; el freni çekilince ve indirilince hava boşaltma sesi. Dinleyici kabindeyse yol sesleri boğuk ve kısık.
- **BusFuel:**
  - Depo 220 L, %55 ile başlar.
  - Tüketim motor gücünden: özgül tüketim 195 g/kWh × düşük yük ve yüksek/çok düşük devir cezaları, + rölanti, × 1,5 oyun ölçeği (90 km/h sabitte ~27 L/100 km).
  - Tüketimi owner hesaplar ve yazar. Doldurmayı sunucu yapar (`FillServerRpc`): pompaya 18 m içinde ve durmuşken 8 sn, 12 TL/L, rapora "Yakıt".
  - Depo biterse motor durur. %15'te uyarı ve `Lamp_LowFuel`.
  - `Gauge_Needle_Fuel` varsa göstergede (E..F ±60°), yoksa HUD'da yüzde, litre ve anlık L/100 km.
- **FuelPump (TripManager.BuildFuelStation):**
  - Otogar ve mola yerlerinde; durak yerelinde (15,5, 0, 1,6), otobüsün hemen arkasında kaldırımda, kalkış yarıçapı içinde.
  - Durak modelinde `Point_FuelPump` varsa oraya konur.
  - Model: `Assets/Models/stops/FuelStation.glb` (yoksa yer tutucu ada + 2 pompa).
- **Gece:**
  - Ay ışığı ve gece ortam ışığı artırıldı.
  - `StreetLights` (Environment'ta): rotadaki 754 `Point_Light`'tan kameraya en yakın 18'ine spot ışık; `Env_LampLight` camları parlar.
  - Otobüs: tavan şeritleri parlar, koridor boyunca 4 nokta ışık, gösterge paneline yumuşak bir ışık (`BusExteriorLights`).
  - Trafik: karanlık veya yağmurda `Car_Headlight`/`Car_Taillight` parlar (MaterialPropertyBlock), kameraya en yakın 6 araca gerçek far.
- **WindscreenRain:**
  - Ön cam düzlemi, cam mesh'inin öne bakan üçgenlerinden kurulumda hesaplanır.
  - Yağmurda damlalar (hızla artar, en fazla 260), hızda yukarı kayar. Silecek kolu üzerinden geçtiği damlaları siler, yağmur bitince kurur.
- **Modeller geldi ve batch probe ile doğrulandı:**
  - `Bus_Big.glb`: `Blinker_FL/FR/RL/RR/SL/SR`, `Lamp_Turn_L/R`, `Lamp_Retarder`, `Lamp_Handbrake`, `Lamp_LowFuel`, `Gauge_Needle_Fuel` (yakıt kadranı küme sağındaki ek kutuda).
  - `Assets/Models/stops/FuelStation.glb` (ada, 2 pompa, MOTORİN tabelası).
  - Geçici lensler artık kurulmuyor.

## İnceleme düzeltmeleri
- **Sahiplik devri (`Vehicle.TakeOverDriverState`):** otobüsün sahibi değişince (sürücü inince sunucu, ya da yeni sürücü) yeni sahip ağdaki sinyal ve el freni durumunu devralır; dörtlü açık bırakıldıysa açık kalır. Korna bırakılır, retarder 0'a iner ve ağa geri yazılır. Böylece sürücü inince istemcilerde korna takılı kalmaz, sunucu da istemcilerle aynı durumu görür.
- **Yolda yakıt biterse:**
  - L ile yakıt yardımı çağrılır: 45 sn sonra 40 L gelir, ücret 250 TL + 40 L × 12 × 1,5, rapora "Yakıt" olarak yazılır.
  - Patlak lastik varsa L önce lastikçiyi çağırır; depo boşken lastikler sağlamsa L yalnızca yakıt yardımını çağırır.
  - HUD: "YAKIT BİTTİ - L: yakıt yardımı" ve geri sayım.
  - Dev menüsü: "Depoyu doldur", "Yakıtı bitir".
- **Kariyer dev butonları:** seviye düşürme ve "Kariyeri sıfırla" açılmış yetenekleri de temizler; puanlar iade edilir, yetenek ağacı eksi puan göstermez.

## Ses ve sinyal ayarları
- Motor: `VehicleEngineAudio` "EngineGrowlSound" katmanı (homurtu).
  - Her ateşlemede derin gürültü itişi ve 45–70 Hz vuruş; silindir güçleri düzensiz, her iki ateşlemede bir ağırlaşan "lope".
  - Altında krank / 2. / 3. derece uğultusu.
  - Kendi alçak geçiren filtresi 260→480 Hz (gazla açılır). Düşük devirde ve yükte en güçlü.
  - Tıkırtı 0,2 → 0,15'e indirildi.
- Retarder yalnızca gaz pedalına basılmıyorken çalışır. Hız sınırlayıcı gazı kessin kesmesin pedal basılıysa devre dışıdır.
  - Devrede olma durumu `netRetarderActive` ile senkron.
  - Ses, `Lamp_Retarder` ve HUD buna göre değişir; HUD gazdayken "Retarder 3 (gazda bekliyor)" gösterir.
  - Ölçüm: 3. kademe gazda devrede değil (yük 0), gaz bırakılınca devrede (yük 0,60).
- Sinyal lambalarının her birinde yolu ve gövdeyi aydınlatan küçük amber nokta ışık var ("BlinkerGlow", menzil 3,2 m); lamba yanınca yanar.
- Sinyal rölesi sesi "tik-tak": çekişte keskin kontak + 2,35/4,1/6,2 kHz metal çerçeve çınlaması, bırakışta daha boğuk ve alçak; ikisinde de plastik gövde vuruşu (520/380 Hz).
- `TrafficManager`: far ışıkları ilk gerektiğinde oluşturulur, sahne kapanırken oluşturulmaz.

## Oyun hissi: menüler, ses dünyası, görsel kimlik
- **MainMenu** (çalışma zamanında kurulur, kalıcı):
  - Başlık ekranı: otobüsün etrafında dönen kamera ("MenuCamera", kendi kökünde) ve menü müziği.
  - Butonlar: Devam Et / Yeni Kariyer / Çok Oyunculu / Ayarlar / Çıkış.
  - Yeni Kariyer: isim + firma (`PlayerProfile`); kayıtlı kariyer varsa sıfırlanır (uyarılır).
  - Tek oyunculu: `MultiplayerMenu.StartPrivateHost` (LAN'da yayınlanmaz). Çok Oyunculu, Türkçeleştirilmiş lobiyi açar.
  - Yükleme ekranı: oyuncu ve sefer hazır olana kadar (en az 3 sn) ipuçlarıyla.
  - `MainMenu.ReturnToMainMenu`: NetworkManager'ı kapatıp yok eder, iki kare bekler, sahneyi yeniden yükler (eski NM yeni olanın Singleton kaydını silmesin diye).
- **SettingsMenu:**
  - ESC: fare, ana ses, müzik/radyo, arayüz efektleri, görüş açısı (FPS, 50–100°), TPS kamera uzaklığı (×0,6–2); Devam / Kontroller / Ana menü / Oyundan çık.
  - P: geliştirici paneli.
  - Panellerden biri açıkken oyuncu hareket etmez ve bakmaz.
  - `PlayerController.FieldOfView` / `CameraDistance` PlayerPrefs'te.
- **Ses:**
  - `GameAudio`: müzik ve efekt sesleri, butonlara otomatik tık sesi, seviye atlama ve sefer sonu jingle'ı, menü müziği.
  - `AmbientSound`: duraktaki kalabalık, otogar anonsları (Tolga TTS, ding-dong + PA filtresi), gündüz kuşlar.
  - `TrafficManager`: en yakın 6 araçta motor/lastik uğultusu (Doppler).
  - `BusRadio`: Kapalı / Muavin FM / Türkü Radyo / Haber Radyo. Torpidodaki `RadioUnit`'e E, sürerken R. Kanal senkron; kanal tanıtımı + jingle + karışık parçalar; `Resources/Audio/Radio/<Kanal>/` klasörüne eklenen parçalar da çalınır.
  - Ses dosyaları: `Assets/Resources/Audio/` altında. Anons ve haberler Windows "Microsoft Tolga" TTS ile; müzik ve jingle'lar Python ile sentezlendi (geçici, değiştirilebilir).
- **Görsel kimlik:**
  - Font Rubik (`Resources/Fonts`, OFL) → `UiTheme.Font`, tüm UI ve 3D yazılarda.
  - 3D yazılar artık derinlik testli (`Resources/Shaders/Text3D.shader`, `UiTheme.Text3DMaterial`); sahnedeki TextMesh'ler oyun başında buna geçirilir.
  - Post-processing: oyuncu kamerasında açık + SMAA. Profilde Bloom 0,55, ACES, renk ayarı, vinyet 0,24.
- **Bildirimler:** yuvarlak şerit + ikon + renk (bilgi/başarı/uyarı/ceza; türü metinden çıkar, `TripHud.Toast(mesaj, tür)` ile de verilebilir). Durum satırı yarı saydam plaka üstünde.
- **Yolcular:** başlarının üstünde ikon (çay isteği / bilet / mutsuz). Yazı ve memnuniyet yalnızca oyuncu bakınca; konuşma yakındayken.
- **BusLivery:** host'un firma adı otobüsün iki yanında ve arkasında (senkron); menüde yerel profil gösterilir.
- Lobi metinleri ve sürüş komutu ("E - Direksiyona geç") Türkçe.

## Yolcu sayısı
- Seferdeki yolcu sayısı = 2 + seviye (en az 3). Üst sınır yok; yalnızca otobüsün koltukları (32) ve sahnedeki yolcu havuzu sınırlar.
- Yolcu havuzu 12 → 32 (`PassengerPoolSize`), bagaj havuzu 45 → 63 (`BagsPerSizeAndColor` 7).
- Test (seviye 40): 32 yolcu, 46 bagaj, hata yok.

## Sürüş hissi ve yolcu konforu
- İkram istekleri seyrekleşti: ilk istek 50–110 sn, sonrakiler 140–280 sn arayla (önce 15–30 / 40–80).
- Konfor cezaları hafifledi: rahat ivme 2,5 → 3,2 m/s², sert sürüş cezası saniyede 2 → 0,6 (m/s² başına), sert hareket eşiği 6 → 7,5 m/s², ceza 12 → 6.
- Direksiyon: tuş girdisi rampalanıyor (tam kilit ~0,55 sn, merkeze dönüş daha hızlı); tekerlekler SmoothDamp ile 0,12 sn gecikmeyle izliyor; dönüş hızı yüksek hızda %45'e iniyor.
- Sürücü inince:
  - Otobüs hareket halindeyse %18 frenle yumuşakça yavaşlar, durunca park freni kademeli devreye girer. Önceden tam park freni anında devreye giriyordu (20→0 km/h yarım saniyede).
  - Asıl sarsıntı oyuncunun kapsülünden geliyordu. Otobüs bu makinede simüle edilirken `Physics.SyncTransforms` yalnızca kinematik otobüste çağrılıyordu; kapsül bayat konumdan hareket edip otobüse takılıyor, otobüsü frenliyordu. Artık otobüs içindeyken her karede senkronlanıyor.
  - Ek güvenlik: `CharacterContacts` (contact modification) kapsül-otobüs simülasyon temaslarını yok sayar. Bayrak otobüsün katı collider'larında açık; kapsül tarafında Unity uygulamıyor.
  - İniş noktası, kapsülün altı zeminden 5 cm yukarıda olacak şekilde seçiliyor. Kapsül inişten 0,3 sn sonra açılıyor.

## Dünya görünümü: dokular, ot, rüzgâr, ıslak yol, ışık konileri (2026-10-03, batch kurulum + edit/play-mode render probe ile doğrulandı, oyunda sürülmedi)

- Dokular: `Assets/Textures/Ground/<Ad>/<Ad>_Color|Normal|Roughness.png` (Asphalt, Grass, Gravel, Concrete, Plaster). Blender'da procedural bake edildi, 2K, dikişsiz. Import ayarlarını `ImportGroundTextures` yapar (normal map, roughness linear).
- Rota modelinde UV yok. Bu yüzden `MuavinSim/Ground` (`Assets/Shaders/MuavinGround.shader`) dokuyu dünya uzayından yansıtır: düz zeminde yukarıdan, `_TRIPLANAR` ile üç eksenden (bariyer, balast, cephe).
  - Koordinatlar vertex'te, kameraya yakın kaydırılmış bir orijinden hesaplanır (`MuavinGroundUV`, 512 karo adım). Rota 58 km'ye uzanıyor ve float orada piksel başına ~4 mm'ye düşüyor.
  - Gürültü periyotları bu adımı böler. Değiştirirsen sıçrama olur.
  - İkinci katman (`_LAYER2`) gürültü lekeleriyle görünür: banket ve refüjde çakıl, şeritte aşınıp asfaltın görünmesi.
  - `_MuavinWetness` ile yukarı bakan yüzler koyulaşır ve parlar; `_PuddleAmount` su birikintisi verir.
- Malzemeler `Assets/Materials/Environment/Ground_*`, `Foliage_*`, `Bld_Plaster`, `Light_Cone`. `SetupWorldLook` (SetupPostProcessing'den sonra) bunları bir kez oluşturur; düzenlemeler korunur. Yeniden üretmek için `.mat` dosyasını sil.
- `RouteSurfaces` (Environment): rota ~26.000 objelik prefab instance olduğu için malzemeler sahnede override edilmez. Başlangıçta malzeme adına göre değiştirilir: Asphalt, Shoulder, RoadLine, Grass, Median, Concrete, Fuel_Ground, Ballast, Env_Leaves*. `[DefaultExecutionOrder(-100)]`.
- `RouteBuildings.facadeMaterial`: Bld_Wall* yerine sıva gelir, modelin ya da kutunun rengi korunur (MPB `_BaseColor`).
- Rüzgâr: `MuavinSim/Foliage`. Ağaçlarda ağırlık objenin orijine göre yüksekliğidir (`_WindHeight`); otta vertex color alfasıdır. `WorldEnvironment` `_MuavinWind` ve `_MuavinWindDir` global'lerini ayarlar (bulut ve yağmurla artar).
- Ot kümeleri: `RoadsideGrass` (Environment), `GrassClumps.glb`'nin 6 mesh'i, GPU instanced, GameObject yok.
  - Yol 16 m'lik parçalara bölünür, kameranın ±130 m çevresi raycast'le doldurulur. Kenarda sık, dışa doğru seyrekleşir. Uzakta zemine gömülerek kaybolur (`_FadeStart/_FadeEnd`).
  - Yalnızca rota modelinin `Ground*`/`Road_Median` collider'ları kabul edilir (`RoadGenerator.RouteRoot`). Otogarın kendi "Ground" parçası var; bu kontrol olmadan otlar otogar zemininden çıkıyordu.
  - TripManager durak kurunca `RoadsideGrass.ClearArea` ile durağın altı temizlenir (RouteBuildings ile aynı yerde).
- Sis: `ExponentialSquared`, yoğunluk = 1.63 / eski bitiş mesafesi (~%93 sis orada).
- Gün doğumu/batımı: güneş açık ve 0–6° iken bloom ×1.9'a kadar çıkar ve ısınır, `ScreenSpaceLensFlare` girer. Volume profilinin runtime kopyası kullanılır, asset değişmez. Play probe: 19:36'da bloom 0.97, flare 0.77.
- Sokak lambaları: her lambanın altında `MuavinSim/LightCone` konisi (additive, instanced, kameraya 350 m içinde). `coneIntensity` 0.12; 0.35 fazla teatral duruyordu.
- Farlar: `BusExteriorLights` kısa far cookie'si üretir (üstte keskin kesim, sağda 15° yükselen basamak).
- Otobüs: `Bus_Paint` Complex Lit, clear coat (0.95). `Bus_Chrome`/`Gauge_Chrome` metalik 1. Otobüsün ortasında realtime `PaintReflections` probe'u var (her karede bir yüz, 128 px). Near clip 7.5 m olduğu için otobüsün kendisini değil çevresini görür.
- Denenmedi / açık: gerçek oyunda FPS etkisi (realtime probe + ot) ölçülmedi. SSR, URP 17.6'da `URP_SCREEN_SPACE_REFLECTION` derleme bayrağının arkasında olduğu için kullanılmadı. Asfalt ile çim arasındaki geçiş yumuşatılmadı: modelde UV ya da vertex color yok, kenarı otlar kırıyor.

## Gece ışıkları: pencereler, farlar, selektör, sokak lambaları, tavan LED'i (2026-10-03, batch kurulum + edit-mode render + play-mode far testi ile doğrulandı, oyunda sürülmedi)

- Bina pencereleri: `MuavinSim/Window` (`Assets/Shaders/MuavinWindow.shader`), `Window_Lit.mat`.
  - glTFast her malzemeyi ayrı renderer ve mesh olarak getiriyor. `BuildingWindowMeshes` her modelin `Bld_Window`/`Bld_Shop` mesh'ini kopyalar: köşeleri ortak yüzler bir pencere sayılır, her pencereye rastgele vertex color verilir (r: hangi oranda yanacağı, g: ışık tonu, b: dükkân). Kopyalar `Assets/Prefabs/BuildingMeshes`'e kaydedilir ve her kurulumda yeniden üretilir (13 parça, 513 pencere).
  - `RouteBuildings` `windowSources` içindeki mesh'leri `windowMeshes` ile değiştirir, pencere malzemesini her kaynak rengin kopyasıyla verir. Bina başına konuma göre daha çok ya da daha az pencere yanar.
  - Saat: `WorldEnvironment.WindowsLitShare` → `_MuavinWindowsLit`: akşam %22, gece yarısına doğru %10, gece 1–5 arası %5, sabah erken %12; karanlıkla birlikte geçiş yapar. `_MuavinShopsLit`: 08–22.30 arası %90, sonra %12.
- Farlar (`BusExteriorLights`):
  - Kısa far `headlights`, uzun far `highBeams` (`HighBeam_L/R`: düz, 40° spot, 230 m).
  - Lambalar 0,8 m yükseklikte ve yola sıyırarak vurur (15 m'de ışının ~%5'i yola düşer). Eski yoğunluk 6 yolda görünmüyordu. Şimdi kısa far 12000, uzun far 26000.
  - Cookie'ler yolun dar şeridinde üstel olarak yükselir (`exp(dik × v)`), böylece yakın yol bastırılır, ışık ileri atılır. Kısa farın sağ yarısında 15° yükselen kesim var.
- Uzun/kısa far ve selektör: `Vehicle` U ile `highBeam`'i açıp kapatır, Y basılıyken `flashHeld` olur. Sahibi yazar, `netHighBeam`/`netFlash` ile herkese gider. Uzun far ışıklar açıkken çalışır; selektör motor çalışıyorsa gündüz de çalışır. Sürücü değişince selektör bırakılır, uzun far durumu korunur. Yardım ekranına (H) eklendi. Gösterge panelinde mavi uzun far lambası yok (modelde `Lamp_*` arasında böyle bir lamba yok).
- Sokak lambaları: havuz 24, yoğunluk 320, menzil 35. Batwing cookie ile yan tarafa düz altına göre daha çok ışık gider, direkler arası da aydınlanır. Eski menzil 16 m, 9 m yükseklikteki başın hemen altında bitiyordu.
- Tavan: modeldeki `Bus_CeilingLight` lamba sıraları (tavan düz, y 3,61, iki sıra) `CeilingLedStrips` ile önden arkaya 10,7 m'lik iki LED şeridine dönüşür (`CeilingLED_L/R`, `Bus_CeilingLight_LED` malzemesi). Lambaların altına sıcak nokta yapmasın diye şeridin 0,9 m altında 7 yumuşak nokta ışık var. Model değişikliği gerekmedi.

## Muavin ve otobüs düzeltmeleri (2026-10-03, batch kurulum + play-mode testleriyle doğrulandı, oyunda oynanmadı)

- Korna: `BusSignals.BuildHorn` seamless döngü oluyor. Eski kod flutter'ı fazın içinde `t` ile çarpıyordu; perde klip boyunca kayıyor, 1 sn'de başa dönüyordu ("viuw viuw"). Artık faz örnek örnek toplanıyor. Tonlar ve 7 Hz flutter 1 sn'de tam tur atıyor.
- İkram balonu: oturan yolcunun yazısı ve ikonu (`Passenger.PlaceOverAisle`) başın biraz üstünde, koridora doğru duruyor. Pencere koltukları bagaj raflarının altında (raf 2,9 m, tavan 3,61 m, zemin 1,65 m, model koordinatları). `BusInterior.AisleZ` eklendi.
- Bavul çarpması:
  - `CharacterContacts` artık yalnızca kapsül–araç temaslarını yok sayıyor (`RegisterVehicle`). Önceden kapsüllerin bütün simülasyon temaslarını sildiği için bavullar insanlardan geçebiliyordu.
  - Pickup'larda `ContinuousSpeculative` var. 12 m/s'de kapsül yarıçapı (0,22 m) kadar yol alan bavul tünelleme yapıyordu.
  - Sunucuda `PickupInteractable.OnCollisionEnter`: ≥ 9 m/s ile bir oyuncuya çarpan bavul (atan kişi 0,4 sn muaf) → `PlayerController.ServerKnockDown` → herkese `KnockDownRpc`. Oyundaki bavulların hepsi 1 kg, bu yüzden eşik momentum değil hız.
- Ragdoll: `Ragdoll` (figürde, ilk ihtiyaçta kurulur): HumanRigged kemiklerine gövde, collider ve CharacterJoint ekler.
  - 3,5 sn yerde kalır. Sahibi hareket edemez, kamera arkadan bakar, elindeki düşer.
  - Gövde nerede durduysa orada kalkar (sahibi kapsülü taşır).
  - Sürerken ve muavin koltuğunda oturan devrilmez. NPC yolcular için yok.
- Rotadaki yazılar (`LiveryOnBody`): hull sınırları aynalara kadar uzandığı için yazılar havada kalıyordu. Artık boya/cam üçgenlerine dışarıdan atılan ışınla (kendi Möller–Trumbore'umuz; geçici MeshCollider edit modunda vurmuyordu) gövdeye, 4 mm açığa, yüzeye dik konuyor.
- Arka titreme: eski modelde `EngineHatch` ve `Trim_RearLouvers` gövdenin arka yüzüyle aynı düzlemdeydi (z 6,65). Model revizyonunda (2026-10-03) gövdeden kapağın ve panjurun arkasındaki yüzler silindi; koddaki geçici 8 mm kaydırma (`LiftRearSkins`) kaldırıldı.
- Teker yalpası: model değil (aks sapması < 0,2°, göbek kayması 0 mm). `UpdateVisual` her fizik adımında dünya ekseninde `RotateAround` ekliyordu; gövdenin simüle ve interpolasyonlu dönüşü arasındaki fark birikip eğim yapıyordu. Artık açı tutuluyor ve dinlenme pozuna mutlak uygulanıyor (`spinAngle`).
- Muavin koltuğu:
  - Model revizyonunda `Seat_Muavin` yola bakıyor (0,17 / 1,05 / -5,65, glTF); koddaki çevirme kaldırıldı.
  - `CrewSeat` (E otur / E kalk; sunucu tek kişiye verir, çıkan oyuncuda boşalır). `PlayerController.SitDown/StandUp`, `netSeated` ile oturma pozu herkese görünür.
  - Kalkışta zemin aşağı ışınla bulunur (basamak ile koridor farklı yükseklikte).
- Aynalar: `BusMirrors`. Her ayna kafasının krom yüzüne (ya da varsa modelin `Mirror_Glass_L/R`'ına) bir cam quad'ı konur.
  - Sürücü gözünün cam düzlemindeki yansımasından bakan, near plane'i camda olan (oblique) bir kamera görüntüyü RT'ye çizer; görüntü yatayda çevrilir.
  - Cam 12° içe, 11° aşağı ayarlı. Göz: kokpit görünümündeki sürücünün başı, yoksa `Point_DriverEye`.
  - Yalnızca yerel kamera 25 m içindeyken render alır. Cam modeldeki `Mirror_Glass_L/R` (0,30 × 0,45 m); modelin kendi cam renderer'ı kapatılır, çalışan cam 4 mm önüne gelir.
- Uzun far göstergesi: modeldeki `Lamp_HighBeam` (`Lamp_Blue`) uzun far ya da selektörde `BusExteriorLights.dashHighBeam` ile mavi yanar.

## Arka lambalar, çok oyunculu otobüs içi senkron, insan katmanları (2026-10-03, batch kurulum + tek host play testi; iki oyunculu test yapılmadı)

- Fren ve geri vites: `BusExteriorLights.UpdateRearLamps`, senkron `BrakeAmount` ve `Gear == -1` üzerinden çalışıyor (motor çalışırken).
  - Model revizyonuyla (2026-10-03) ayrı objeler geldi: `Lights_Tail` konum lambası (farlarla sönük yanar), `Lights_Brake` (kümeler ve yüksek fren şeridi) yalnızca frende parlak. Model ayrı fren lambası vermezse kuyruk camları frende parlar. Her kümenin arkasında yola kırmızı ışık düşen bir spot var.
  - Geri viteste beyaz camlar (modeldeki `Lights_Reverse`, yoksa geçici `ReverseLens_L/R`) yanar; yola 70 yoğunlukta, 18 m menzilli beyaz spot düşer.
  - Kurulum: `SetupRearLamps`.
- Otobüs içindeki oyuncular:
  - Sebep: oyuncunun NetworkTransform'u dünya konumu gönderiyordu. Diğer makinelerde bu, otobüsün yolcunun makinesinde bir tur önce bulunduğu yere göre konumdu; hızda metrelerce geride kalma, zemine gömülme ve zıplama yapıyordu.
  - Çözüm: `PlayerController.SyncRide`. Sahip, bindiği otobüse (ayakta, direksiyonda, muavin koltuğunda) göre yerel konum ve yaw'ı yazar (`netRideBus`, `netRiding`, `netRideLocal`, `netRideYaw`). Diğer peer'ler figürü otobüse göre, kendi gördükleri otobüs içine yerleştirir (LateUpdate, NetworkTransform'un üstüne), yerel uzayda yumuşatarak.
- Otobüs hızı: sürmeyen makinelerde hız, fizik adımları arasındaki yer değişiminden hesaplanıyordu. Gövde orada yalnızca Update'te hareket ettiği için aynı kareye düşen iki adımda hız 0 çıkıyordu ("hız sıfırlama", teker takılması). Artık sürücü `netForwardSpeed` gönderiyor.
- İnsan katmanları: `Hair_Bald`, `Glasses`, yelek ve ceket vücuda 1–5 mm yakındı ve z-fighting yapıyordu. Model revizyonunda (2026-10-03) hepsi en az ~5 mm uzakta; koddaki geçici dışarı alma kaldırıldı.
- Ön kapı: merdiven boşluğunun yan panelleri ve basamaklar model revizyonunda kapatıldı (basamaktan render ile kontrol edildi).
- Arka şirket yazısı: revize modelde sabit yükseklik havalandırma ızgaralarına denk geliyordu. `ClearPaintHeight` arka pencerenin altından başlayarak yazının genişliği boyunca ışınların yalnızca boyaya değdiği ilk yüksekliği seçiyor.

## Kabin ışığı, çevirme sıklığı, build'de pembe, güç, radyo, elle yakıt (2026-10-03, batch kurulum + tek host play testi)

- Kabin ışıkları: sürücü I ile Otomatik (karanlıkta yanar) / Açık / Kapalı arasında geçer. `Vehicle.CabinLights`, sahip yazar (`netCabinLights`); `BusExteriorLights` buna göre yakar.
- Polis çevirmesi: `policeMinSpacing` 2 km. Bir çevirme bittikten sonra 2 km dolmadan yenisi kurulmaz; aradaki ihlal unutulmaz, sonraki çevirmeye kalır. Dev komutu yine anında kurar.
- Çevirme eğimde: model düz kurulmuş (konilerden biri 60 m, uyarı tabelası 90 m geride). `TripManager.SettleOnGround` her üst parçayı altındaki zemine indirir; `Point_*` işaretleri en yakın parçayla birlikte iner. Play testinde koniler zemine tam oturdu.
- Build'de pembe görünme: `GameObject.CreatePrimitive` build'de built-in pipeline'ın varsayılan malzemesini veriyor (URP'de pembe): çaydaki sıvı, radar direği. `Shader.Find` de build'de, hiçbir malzemenin kullanmadığı shader'ı bulamıyor (yağmur parçacıkları malzemesiz kalıyordu).
  - Çözüm: `RuntimeMaterials`. Runtime'da yaratılan bütün malzemeler `Resources/RuntimeMaterials` şablonlarından (Lit, LitEmission, LitTransparent, Unlit, UnlitTransparent, ParticlesUnlitTransparent) kopyalanıyor; şablonlar build'e gerekli varyantlarıyla giriyor (`SetupRuntimeMaterials`).
  - Runtime'daki bütün `CreatePrimitive` çağrıları `RuntimeMaterials.Primitive`'e çevrildi. `Shader.Find` yalnızca Resources'taki Text3D için kaldı.
  - Build'de denenmedi.
- Dev araçları (P): "Güç -%20 / +%25". `Vehicle.netPowerScale` (sunucu, %25–300) sürüş kuvvetini çarpar.
- Radyo: yeni kanallar Arabesk 95.4 (Gurbet, Yaralarim, SonOtobus) ve Yol Pop 102.8 (YolaCikiyorum, CamKenari, Muavin); Muavin FM'e SabahYolu, Mola; Türkü Radyo'ya HalayYolu, UzunHava.
  - Parçalar Python ile sentezlendi (eklemeli ve gürültü enstrümanları, makam aralıkları mikrotonal; -14,5 dBFS RMS, mono 32 kHz). Script: oturumun scratchpad'indeki `radio_synth.py`; projeye eklenmedi.
  - Kanal tanıtımları Windows'un Türkçe sesi (Tolga, WinRT) ile jingle üstüne yapıldı.
- Elle yakıt: pompada E tabancayı alır (`BusFuel.PumpServerRpc`, hortum pompanın `AnchorPosition`'ından çıkar). Otobüsün yakıt kapağında (`FuelInlet`) E takar; takılıyken 18 L/sn dolar (sahibine 0,25 sn'de bir yazılır). E ile çıkarılır, pompada E ile asılır.
  - Hortum 9 m'den fazla uzarsa ya da otobüs kalkarsa tabanca pompaya döner, o ana kadar dolan yakıtın parası yazılır.
  - Görsel: `FuelNozzleVisual` (tabanca ve sarkan hortum; tutan kişide kameranın önünde, diğerlerinde figürün elinde).
  - Modeller (2026-10-03):
    - `FuelNozzle.glb` (ağız +Z, `Point_HoseAttach`, `Point_Spout`).
    - `FuelStation.glb`: `Nozzle_1/2` yuvada, `Point_HoseAnchor(_2)`. Kod 1. pompanın çıkışını ve tabancasını kullanır.
    - Otobüs: sağ yanda `FuelFlap`, `FuelCap`, `Point_FuelInlet` (glTF z 3,2, +Z dışarı). Tabanca takılıyken kapak ve tapa gizlenir. Pompa çıkışından dolum ağzına hortum 7,9 m (sınır 9 m).
    - Çevirme parçalarının orijinleri kendi tabanlarında; `Point_SignText` tabelanın çocuğu.
    - Model yoksa: kapı tarafında geçici kapak, yer tutucu tabanca.
  - Yakıt yardımı (L) eskisi gibi otomatik.

## Cila 1: muavin koltuğu, bavul sapları (2026-10-03, batch kurulum + zemin haritası probe'u)

- Muavin koltuğu girişi kapatıyordu (şoför koltuğuyla arası 0,4 m, kapsül 0,44 m). Model güncellendi: `Seat_Muavin` artık `Platform_Muavin` (kapı tarafı duvarda, şoför koltuğunun arkasında, üstü 1,66) üzerinde, yola bakıyor; `Point_MuavinSeat` oturma noktası. Koddaki geçici kaydırma kaldırıldı; `MuavinSeatPoint` modelin noktasından (5 cm aşağı), platform `SolidParts`'ta kutu collider. Zemin/kapsül haritası: kapı → basamaklar → koridor boyunca kapsül merkezi için ~0,6 m serbest şerit (gerçek genişlik ~1 m).
- Bavul sapları pembeydi: bavul modellerinde sap primitive'inin malzemesi yok, glTFast'ın `glTF-Default-Material`'ı pembe çiziyordu. `BaggageSceneSetup.ApplyBagMaterials` bavulların malzemelerini proje URP Lit kopyalarına çeviriyor (`Assets/Materials/Bags`, bir kez); malzemesiz parça `Bag_Handle` (koyu gri) alıyor.
- Diğer modellerde malzemesiz parça: `Cartoon_Cup` ve `Cologne` (tek parça). İkisine de kodda malzeme veriliyor (`ModelFit`), pembe değil.

## Cila 2: bildirimler, ayak sesleri, kamera hissi (2026-10-03, play-mode probe)

- Bildirimler (`TripHud.Toast`) yukarıdan kayıp solarak giriyor, küçük bir "pop"la; 4,5 s kalıyor (kuyrukta başka varsa 2,6 s) ve solarak çıkıyor. Her bildirim türünün sentez zili var (`GameAudio.Notify`): başarı yükselen iki nota, uyarı iki eşit vızıltılı nota, ceza/mutsuz alçalan, bilgi tek ince çan; en fazla 0,3 s'de bir.
- Ayak sesleri (`Footsteps`, oyuncular ve yolcular, her peer'da 3D): durduğu şeye göre (otobüsün çocuğuyken otobüse göre) yürüme ölçülüyor, adım boyu 0,75 m; otobüs zemininde boğuk tok, dışarıda çakıllı. Çömelince kısık ve sık; oturan yolcu/oyuncu, yerde yatan, 9 m/s üstü (taşınma/ışınlanma) sessiz. Probe: 14,9 m'de 19 adım.
- FPS yürürken kafa sallanması (adım başına bir iniş, ayaktan ayağa hafif salınım; çömelik ve içecek tutarken daha az), durunca yumuşakça sıfırlanıyor. `PlayerController.HeadBob` (PlayerPrefs `Settings.HeadBob`); ESC ayarlarında "Kafa sallanması: Açık/Kapalı" düğmesi.
- Sürüşte görüş açısı hızla hafif açılıyor (40→110 km/s: kokpitte +4°, takip kamerasında +7°); kokpitte hızla artan hafif yol titreşimi (Perlin, ~7 mm, 0,25° roll). İnince FOV ayara dönüyor. Sürüş tarafı oyun içinde denenmedi (derleniyor).

## Cila 3: nişangah, etkileşim yazısı, çarpma sesleri (2026-10-03, play-mode probe)

- `AimHud` (yerel oyuncuya çalışma anında eklenir): ekran ortasında küçük beyaz nokta; kullanılabilir bir şeye bakınca (`PlayerController.AimingAtSomething`) amber halkaya açılıyor. Yalnızca yürürken serbest kamerada (FPS/TPS, otobüs içi) - sürüşte, otururken, yerde yatarken, menüdeyken ve sabit TPS'te yok (`CrosshairWanted`).
- Etkileşim yazısı: ekran boyutuyla ölçekleniyor (önceden sabit pikseldi, 4K'da küçücüktü), metne oturan koyu hap plaka, hafif gölge, 0,15 s'de kayarak beliriyor; baştaki tuş (" - " öncesi, en fazla 12 karakter) amber ve kalın (`AimHud.Style`). Uzun yazılar artık kesilmiyor.
- Eşyalar (bavul, kutu, içecek) bir yere çarpınca/düşünce tok bir ses: sunucu `OnCollisionEnter`'da görüyor (bağıl hız > 1,8 m/s, nesne başına 0,12 s'de bir), `ImpactClientRpc` ile herkes duyuyor; büyük eşya daha pes, sert çarpma daha yüksek.
- Ayarlar: "Arayüz efektleri" -> "Efekt sesleri" (ayak sesleri ve çarpmalar da buna bağlı); kart 880 px.
- Not: Unity'de `GetComponent<T>() ?? AddComponent<T>()` play modunda editörde çalışmıyor (sahte null) - çalışma zamanı kodunda `TryGetComponent` kullan. Ragdoll eklemesi de buna çevrildi.

## Cila 4: rehber, güzergâh şeridi, canlı yolcular, polis sahnesi, ses ve yağmur (2026-10-03, play-mode probe)

- Kaldırıldı: duraklardaki sentez "kalabalık uğultusu" (`AmbientSound`, filtrelenmiş gürültüydü - kullanıcı "beyaz gürültü" dedi) ve mola/ara duraklardaki 60 m'lik ışık sütunu (`Beacon`). Anonslar ve kuşlar duruyor; durağın yerini artık güzergâh şeridi gösteriyor.
- `FirstTripGuide`: ilk seferde solda görev listesi (bavul yerleştir → bilet kontrol → yola çık → ikram ver → varış), ortak durumdan okunuyor (her peer'da, kim yaparsa). Bitince tost + PlayerPrefs `Guide.FirstTripDone`; `FirstTripGuide.Reset()` sıfırlar (menüde düğme yok).
- `RouteStrip`: alt ortada hat şeridi - kalkış, mola (hatta varsa), varış; otobüs işareti kayarak ilerliyor, üstünde sonraki durağa kalan mesafe ("Biniş"/"Molada"); polis çevirmesi varsa kırmızı nokta. Hat uzunlukları `CurrentLine`'dan, istemcide de doğru.
- `PassengerLife` (yolculara çalışma anında): animasyonun üstüne kemik çevirme - oturanlar etrafa bakıyor, kucağında ekranı yanan telefona bakıyor, uyukluyor (gece daha çok), nefes alıyor, otobüsün ivmesiyle savruluyor (kalkışta geri, frende ileri, virajda dışa). Kuyrukta bekleyenler etrafa bakıyor, ağırlık değiştiriyor. Her peer kendi rastgeleliğiyle.
- Kapılar: hareket ederken kayma hızına bağlı motor/ray sesi, kapanırken üç bip (`BusInterior`).
- Motor çalıştırma: marş motoru sesi (0,85 s, sıkıştırma vuruşları + yakalama öksürüğü), motor sesi marştan sonra giriyor; pano arka ışığı (`Gauge_Marks`, `Gauge_Needle`, `Bus_Screen` kopyaları) motorla titreyerek yanıyor, motor durunca sönüyor. İbre testi zaten vardı.
- Yağmur: zemin shader'ında birikintilere damla halkaları (`MuavinRipples`, `_MuavinRain` globali). `BusSpray`: ıslak yolda her tekerleğin arkasından hız ve ıslaklıkla artan su sisi (arka tekerlekler daha çok).
- Polis: `PoliceOfficer` - modelin sabit `Officer`'ı gizlenip yerine canlı memur (sahnedeki `PoliceOfficerTemplate`'ten kopya, lacivert üniforma, şapka, fosforlu yelek - `HumanAppearance.ApplyPolice`). Otobüs yakında durunca ön kapıya yürüyor, baloncukta repliklerini söylüyor; çevirme bitince "İyi yolculuklar!" deyip arabaya dönüyor, otobüs uzaklaşınca kayboluyor.
- Test edilmedi: memurun kapıya yürüyüşü (probe'da sadece doğduğu görüldü), yolcu pozlarının görünüşü, su sisi ve dalgacıkların görüntüsü, seslerin kulağa nasıl geldiği.

## Düzeltme: çay elde hemen dökülüyordu (2026-10-03)

- `BusInterior.RideAcceleration` FixedUpdate'te konumdan iki kez türev alınarak hesaplanıyordu. Otobüs ağdan (NetworkTransform, Update'te) ya da interpolasyonla hareket ederken fizik adımları onu eşit olmayan sıçramalarla görüyor; 1-2 m/s²'lik kalkış yüzlerce m/s² okunuyor, içecek (eşik 1,8 m/s²) anında boşalıyordu.
- Artık Update'te `Vehicle.ForwardSpeed` (her peer'da senkron ve yumuşatılmış) ve dönüş hızından: boyuna (hız değişimi) + yanal (hız × dönüş), 0,2 s zaman sabitiyle yumuşatılmış, ±40 m/s² sınırlı. `RideLongitudinal` / `RideLateral` ayrıca açık; `PassengerLife` savrulması da bunları kullanıyor. Kaza algısı (yolcu, 7,5 m/s²) hâlâ tetikleniyor.
- Probe: 1,6 m/s² kalkışta ivme 1,6 okunuyor, çay %100 kalıyor. Ağdan sürülen otobüste (iki oyunculu) denenmedi.

## Yeni modeller: LED tabela, radar, yol tabelaları, otogar donatıları, yolcu eşyaları, polis kıyafeti (2026-10-03, görüntülü probe)

- Modeller `muavin-sim-assets` klasöründen projeye kopyalandı (Bus_Big, HumanRigged güncellendi; SpeedRadar, RoadSigns, TerminalProps, PassengerProps yeni).
- **glTF X aynası:** glTFast modeli X ekseninde aynalıyor (Blender'da -X olan Unity'de +X). Radar bu yüzden `localScale.x = -1` ile konuyor; `RouteSigns.Write` aynalı ebeveyn altındaki yazıyı geri çeviriyor. Otogar donatıları tarafı `Point_TireShop`'tan okuyor.
- **Otobüs:** `BusDestinationSign` - ön LED "ANKARA - MAMAK", yan LED sırayla güzergâh / "SEFER n" / saat; yazı paneline bir kare sonra sığdırılıyor, panel hafif turuncu parlıyor. Perdeler, koltuk başı örtüleri, fileler, kol dayamaları modelden geliyor (çarpışma yok). `BusExhaust` - `Point_Exhaust`'tan rölantide hafif, gazda koyu duman, marşta kara puf; motor arızalı/yıpranmışsa daha çok. İkisi de `BusExhaust.AddToBuses` ile çalışma anında ekleniyor.
- **Yol tabelaları:** `RouteSigns` (sahnede "RouteSigns") sabit güzergâh boyunca 98 tabela: her km'de kilometre taşı, terminalden çıkışta ve her 10 km'de hız sınırı, her 6 km'de mavi mesafe tabelası (sıradaki 3 hat şehri ve km - uzun adlar küçülüyor), her şehirden 600 m önce yeşil çıkış tabelası. Durak varken alanındakiler gizleniyor.
- **Radar:** `SpeedRadar.glb` (geçici silindirler yalnızca model yoksa). Yakalanınca `RadarFlashClientRpc` ile çift flaş (Light_Flash); geçilince radar 8 s daha duruyor (eskiden anında kayboluyordu).
- **Otogar:** `AddTerminalProps` - kapının yanında peron tabelası (numara 3 + hat), bekleme alanında 4 bank, kanopinin iki ucunda firma yazıhanesi (ışıklı tabela, firma adı).
- **Yolcular:** `PropKit` (sahnede) + `PassengerLife`: telefon modeli (ekranı parlıyor), yeni "okuma" hali (kitap ya da gazete), yolcuların %30'u yürürken/beklerken elinde poşet. Yolculuk dışındaki (havuzdaki) yolcularda eşya gizli.
- **Polis:** `Cap_Police`, `Outfit_PoliceVest`, `Police_Radio` (HumanAppearance varyantlarına eklendi - eklenmeseydi herkeste görünürdü), açık mavi gömlek. Yelek gövdeye çok yakındı (gömlek içinden görünüyordu): mesh normaller boyunca 2 cm şişiriliyor (`HumanAppearance.Inflate`).
- Görsel olarak kontrol edilmedi: telefon/kitap/gazete pozları (oturan yolcu gerekiyor), radar flaşı, gece yazıhane tabelası, egzoz dumanı (motor çalışırken).

## Trafik: daha doğal sürüş, fren/sinyal lambaları, lamba titremesi (2026-10-03, play-mode probe)

- **Sürüş (sunucu, `TrafficManager.Simulate`):** her sürücünün kendi takip süresi (araba 1,1-2,1 s, kamyon 1,8-2,4 s) ve dakikalar içinde ±%3,5 gezinen hızı var. Virajdan önce yavaşlıyor (`CurveSpeed`: önündeki 20-60 m'nin eğriliği, yanal 2,6 m/s², kamyon 2). Kalkış yumuşak ve hızlandıkça azalıyor (kamyon daha ağır); fren boşluğa göre 2-7 m/s².
- **Şerit değiştirme:** önce 1,2-2,4 s sinyal, sonra şerit hâlâ boşsa S eğrisiyle geçiş (yanal 1,4 m/s'ye kadar hızlanıp yavaşlayarak). Ardından 4-8 s bekleme (sinyal - vazgeç - sinyal döngüsü olmasın). Korna verilince hemen kenara çekiyor. Probe: 40 s'de araç başına dakikada 1,5 şerit değişimi, sinyal süresi %3.
- **Lambalar (her peer):** `Car.flags` (fren, sol/sağ sinyal) senkron. Fren lambası yavaşlarken ve dururken gündüz de yanıyor. Sinyaller 0,7 s'de bir yanıp sönüyor; `Car_Indicator` üçgenleri araç uzayında sola/sağa bölünüp ayrı malzeme slotuna konuyor.
- **Gövde:** modeller "Tilt" pivotunun altında: frende burun eğiliyor, kalkışta arka çöküyor, virajda dışa yatıyor (büyük araçlarda 1,5 kat). Şerit değiştirirken burun yeni şeride dönüyor.
- **Lamba titremesi:** far, sinyal ve arka lamba yüzleri trim/boya/kasayla birebir aynı düzlemdeydi (ölçüm: aradaki mesafe 0,0 mm; pikapta arka lamba boyayla, kamyonda kasayla). `LampMesh` model başına bir kopya mesh yapıyor ve lamba yüzlerini normalleri boyunca 8 mm dışarı itiyor (başka parçayla paylaşılan köşeleri değil). Kaynakta düzeltmek için Blender promptu verildi.
- Trafik modelleri güncellendi (Blender'da lambalar dışarı alındı): pikap ve kamyondaki arka lamba çakışması kaynağında gitti. Farlar trime yalnızca arka yüzleriyle değiyor (zararsız). Sinyallerin bazı yüzleri trimle hâlâ aynı düzlemde; koddaki 8 mm dışarı itme bunları kapatıyor, o yüzden kalıyor.

## Cila 5: kayıt kasası, para uçuşu, rapor sayacı, anons, fren izi, mola kalabalığı, gün batımı ve sis (2026-10-03, probe + görüntü)

- **Kayıt (`SaveVault`):** bütün kayıtlar (kariyer, yetenekler, profil, ayarlar, rehber) `SaveVault.Commit` üzerinden: PlayerPrefs + `persistentDataPath/save.json` (geçici dosyaya yazılıp yerine konuyor, önceki `.bak`). Açılışta kayıt defteri boşsa ya da dosyadan eskiyse (`Save.Stamp`) dosyadan geri yükleniyor. Kaydırıcılar 0,5 s gecikmeli, odak kaybında ve çıkışta da yazılıyor. Hassasiyet ve ana ses önceden diske yazılmıyordu. Probe: kayıt defterinden silinen para/XP/isim dosyadan aynen geldi. Not: sefer ortasında çökerse o seferin kazancı yine gider (kariyere sefer sonunda yazılıyor).
- **Para:** `MoneyPop` - bilet kontrolünde ücret, ikramda bahşiş yolcunun başının üstünde "+X TL" (yükselip sönüyor, jeton sesi). İkram artık 25 TL bahşiş veriyor (bardağın doluluğuyla, rapordaki bahşişe ekleniyor). Rapor satır satır yazılıyor, toplam tık sesleriyle sayarak yükseliyor.
- **Anons (N, `CabinAnnouncer` → `TripManager.CabinAnnouncementServerRpc`):** duruma göre metin (biniş/ikram/molaya yaklaşma/molada/varışa yaklaşma/varış, Türkçe yönelme eki `Dative`). PA zili, tost, oturan yolcular başını kaldırıyor, 1-2 yolcu cevap veriyor. Her tür seferde bir kez oturan herkese +4 memnuniyet; 8 s bekleme.
- **Fren (`BusSkid`):** 4,5 m/s² üstü frenleme (ya da hızda el freni) lastik cırlaması ve yolda 90 s'de kaybolan iz (tek dinamik mesh, 900 parça).
- **Mola yeri (`RestStopCrowd`):** sahne kurulumu RestStop prefabına model parçalarından `Point_Table_*` (4) ve `Point_Seat_*` (16 tabure + 3 bankta 6 yer) işaretleri ekliyor. Mola tesisinde oturanların yarısı dolu (önlerinde çay bardağı, `PassengerLife.ForceSeated` ile telefon/gazete/uyuklama), bina köşesinde iki sigara içen (elde sigara, duman), büfede 2-3 kişilik sıra. Polis memuru şablonu kullanılıyor.
- **Gökyüzü (`WorldEnvironment`):** gün doğumu/batımında atmosfer kalınlaşıyor (kızıl gök), sis ve ufuk ışığı turuncu-pembe; alacakaranlıkta mor-lacivert. Sabah sisi (gün doğumundan ~1 saat önce başlayıp 09:30'a kadar): görüş 150 m'ye iniyor, güneş zayıf, gölgeler yumuşak.

## Otobüs filosu ve oyun akışı (2026-10-03, probe)

- **Akış:** Yeni kariyer → 5.000 TL ve "Emektar Midibüs" → otogarda biniş (hat seç) → sefer → rapor → para/XP → seviye ile yeni hatlar ve galeride yeni otobüsler. Yolcu sayısı artık hattın talebi (`Line.demandBase + demandPerLevel × (seviye-1)`, ±%15) ile otobüsün koltukları arasındaki küçük sayı; büyük otobüs uzun hatta daha çok bilet demek. Bavullar otobüsün bölmesine göre sınırlı (bölme başına ~10).
- **`BusCatalog`:** 7 otobüs, kötüden iyiye: Emektar Midibüs (14 koltuk, 165 hp, 88 km/s, 1 bölme, bedava) → Midibüs (19, 240 hp, 15k, sv2) → Klasik Şehirlerarası (24, 300 hp, 40k, sv4) → Şehirlerarası (28, 370 hp, 80k, sv6) → **Lüks 3 Dingil = mevcut Bus_Big** (32, 430 hp, 140k, sv8) → Süper Lüks (38, 480 hp, 220k, sv10) → Amiral Gemisi (44, 540 hp, 340k, sv12, 4 bölme). Konfor ve dayanıklılık da artıyor.
- **Etkileri:** güç (`Vehicle` sürüş kuvveti × hp/430), azami hız sınırı, depo (`BusFuel`), arıza sıklığı (`BusEngine` / dayanıklılık), yolcu sabrı (`Passenger`: sarsıntı/bekleme/susuzluk ÷ konfor), kapasite (`TripManager`), kullanılabilir bagaj bölmeleri (`BaggageCompartment.InService`).
- **`Fleet`:** sahip olunan otobüsler + seferdeki (`Fleet.Owned/Active`, SaveVault'ta). Satın alma (seviye + para), seferde kullanma, %60'a satma. Çok oyunculuda hostun filosu (`Vehicle.netBusModel`, her peer'da uygulanıyor).
- **Galeri:** otogardaki ikinci yazıhane "OTOBÜS GALERİSİ" (`GarageDesk`, E) ve rapordaki "Garaj" butonu → `GarageMenu` (liste, istatistik çubukları, al/kullan/sat). Otobüs yalnızca biniş sırasında (biniş yeniden kurulur) ya da seferler arasında değişir.
- **Modeller:** şimdilik yalnızca Bus_Big var; diğerleri Bus_Big gövdesinde kendi renginde (`BusLook`). 32 koltuktan büyük otobüsler (38, 44) kendi modelleri gelene kadar 32'de kalır. Yolcu havuzu 44'e çıktı. Model şartnamesi: `OTOBUS_MODEL_SARTNAMESI.md`. Bagaj bölmeleri artık modeldeki bütün `BayVolume_*` (harf sırası).
- **Sıradaki iş (modeller gelince):** her model için kurulum hattını ayrı çalıştırıp otobüs başına ağ prefabı üretmek ve seferdeki otobüs değişince gövdeyi değiştirmek. Sahne kurulumu şu an tek "Bus" nesnesine bağlı; prefab başına üretim ve çalışma anında değiştirme gerçek modellerle test edilmeli.
- Probe: midibüsle 14 yolcu/10 bavul; galeride Amiral Gemisi alındı (500k → 160k), biniş yeniden kuruldu; kariyer probe sonunda geri yüklendi.
- **Geliştirici paneli (P):** "Önceki otobüs / Sonraki otobüs" kataloğu döngüyle geziyor (bedava filoya ekleyip hemen seferde kullanıyor, sefer sırasında da; binişteyse biniş yeniden kuruluyor; yalnız host). Altında seferdeki otobüsün satırı. "Kariyeri sıfırla" → "Oyunu sıfırla": iki basışta (3 s içinde) `CareerProgress.NewCareer()` (5.000 TL, seviye 1, yeteneksiz, yalnız emektar midibüs, rehber yeniden) + ana menü; profil adı ve firma kalıyor. Dev kartı 1010 px.
- **Otobüs modelleri (2. deneme):** AI'nın sıfırdan ürettiği modeller kötü çıktı. Yeni yol: `muavin-sim-assets/busses/derive/derive_bus.py` (Blender 5.2, `D:\Steam\steamapps\common\Blender\blender.exe -b`), `Bus_Big_with_signs.blend`'den türetiyor. İşlemler: `T` - ek dingili kemeri ve üstündeki pencere birimiyle çıkarır (y -4,55..-3,20, iki düzlem de direklerin içinde; yakıt kapağı çekici dingilin üstüne), `F` - ön modülü çıkarır (y 0,60..2,275, cam ve bagaj kapağı ortalarından; 1,675 m = cam/kapak aralığı), `I` - aynı modülü çoğaltır. Esneyen parçalar (gövde, cam, zemin, tavan, raflar, perdeler, bagaj kapakları, süsler) bisect + kaydırma + kaynakla; diğerleri kaydırılıyor; bagaj kapakları/perdeler parça gruplarına göre yeniden birleşip sıralanıyor; koltuklar 2+1 olarak yeniden diziliyor ve numaralanıyor. `derive_all.sh` altısını üretir: MidiOld (T,F, aralık 1,05) 10,26 m/19 koltuk/2 bölme, Midi (T,F) 10,26/22/2, CoachOld (T, 1,0) 11,93/25/3, Coach (T) 11,93/28/3, SuperLux (I) 14,95/35/4, Flagship (I,I) 16,63/41/5. Katalog bu sayılara güncellendi. Ön/arka yüzleri hâlâ Bus_Big'inki; stil için AI'ya yalnız ek parça/renk değiştirme promptu verildi.
- **Henüz yapılmadı:** otobüs başına prefab üretimi ve seferdeki otobüsün gövdesini değiştirme (sahne kurulumu tek "Bus"a bağlı). Türetilmiş .glb'ler `derive/` klasöründe, projeye kopyalanmadı.

## Her otobüs kendi gövdesiyle (2026-10-03, probe + görüntü)

- 6 türetilmiş model AI stil geçişinden geçti (`Deco_*` parçalar: ızgara, tampon, şerit, klima, spoiler); karşılaştırma: hiçbir korunan parça silinmemiş/kaymamış. `Assets/Models/busses/`'a kopyalandı.
- **Kurulum:** `BuildBusPrefabs()` her katalog modelini sahne otobüsüyle aynı hattan (`SetupBusModel(path)` → iç mekân, kapılar, bagaj, göstergeler, aynalar, yakıt, radyo...) geçirip `Assets/Prefabs/Buses/<Model>.prefab` kaydediyor; sahne otobüsünün RoadGenerator'ı (güzergâh) `CopySerialized` ile kopyalanıyor, rota modeli çalışma anında adıyla bulunuyor (`Route_AnkaraKirikkale`). Malzemeler model başına (`Assets/Materials/Bus/<Model>/`, Bus_Big varsayılan klasörde), menteşe/silecek ağları model başına (`Generated/<Model>_*.asset`; Bus_Big prefabı `Bus_BigPrefab`). Prefablar `BusNetworkPrefabs.asset` ile NetworkManager'a, `TripManager.busPrefabs`'a (katalog sırası) bağlı. Sahne yine Bus_Big ile başlıyor.
- **Çalışma anı (`TripManager.SwapBus`):** seferdeki otobüsün gövdesi farklıysa (`Vehicle.BodyModel`) sefer başında ya da galeride değişim: şoför bırakılıyor (`Vehicle.ServerForceExit`), içerideki oyuncular `PlayerController.LeaveBusOwnerRpc` ile ön kapının önüne, bavul/yolcu havuza, eski otobüs despawn, prefab aynı yerde spawn, sefer devam. Sonradan doğan otobüse egzoz/LED/iz/su sisi `Vehicle.Awake`'te ekleniyor; `NpcFollower` otobüsü her adımda tazeliyor. Probe: midibüsle başladı, oyuncu içerideyken şehirlerarasına sonra amiral gemisine geçildi; tek otobüs, oyuncu kaldırımda, yol/kapak/takograf bağlı, hata yok.
- Denenmedi: başka bir oyuncu bağlıyken değişim (istemci tarafında sahne otobüsünün yok edilmesi ve yeni otobüsün gelişi NGO'ya bırakıldı), oyun ortasında katılan istemci.
- ~~Bilinen: firma adı camdan ters görünüyor~~ → düzeltildi (aşağıda: `PaintText3D`).

## Otobüs çarpanları, sesler, oyuncu listesi, görüş kırpma ve hata avı (2026-10-03, probe + görüntü)

- **Çarpanlar (`BusCatalog.Spec`):** her otobüste `fuelUse` (`BusFuel` tüketimi ×), `moodPerMinute` (sakin sürüşte oturan yolcunun memnuniyeti dakikada artar, `Passenger`), `fareFactor` (bilet = hat ücreti × çarpan, 10'a yuvarlı, `TripManager`), `tipFactor` (mutlu yolcu ve ikram bahşişi ×), `perk` (galeride tek satır). Son üç otobüs belirgin ayrıştırıldı: Lüks 3 Dingil bilet %115/bahşiş ×1,3/+1,5 keyif; Süper Lüks 520 hp, %135/×1,8/+3, yakıt 0,8; Amiral Gemisi 640 hp, %160/×2,5/+5, dayanıklılık ×3, yakıt 0,7.
- **Ses (`BusCatalog.Voice`):** perde, vuruntu (clatter), gürleme (growl), egzoz, turbo, genel ses, parlaklık (alçak geçiren kesme ×), korna perdesi. `VehicleEngineAudio` ve `BusSignals` uyguluyor. Emektar midibüs tiz ve takırtılı, amiral gemisi kalın ve gürlek, kornası pes.
- **"Viuw viuw":** turbo ıslığının perdesi en çok 1,35'e kadar çıkıyor ve sesi ×0,7 (her gaz açışta siren gibi tarıyordu); fren gıcırtısı (`VehicleBrakeAudio`) 2,9 kHz, salınım 1 Hz/±2 Hz, sesi en çok 0,035. Lastik cırlaması (`BusSkid`) sabit perde, ses ×0,32.
- **Firma yazısı (`Resources/Shaders/PaintText3D`, `UiTheme.PaintTextMaterial`):** tek yüzlü, opak kuyrukta (camdan önce), hafif öne çekik. Görüntüyle doğrulandı: dışarıdan görünüyor, içeriden ve otobüsün içinden karşı taraftan görünmüyor.
- **Galeri:** 11 satır (ad, değer, çubuk): motor, hız, koltuk, konfor, yolcu keyfi, dayanıklılık, depo, yakıt verimi, bilet, bahşiş, bagaj. Çubuk rengi seferdeki otobüse göre: daha iyi yeşil, daha kötü kırmızı. Özellik satırı sarı. Eski "model hazırlanıyor" notu kaldırıldı.
- **Oyuncu isimleri (`PlayerNetInfo`, oyuncu prefabında):** ad (profil adı, sahibi yazar) ve ping (sunucu `NetworkTransport.GetCurrentRtt`, saniyede bir). Diğer oyuncuların başında kameraya dönük, gölgeli, uzaklıkla büyüyen isim (45 m'ye kadar). ESC'de "Oyuncu isimleri: Açık/Kapalı" (kafa sallanmasıyla aynı satır, `Settings.ShowNames`).
- **ESC oyuncu listesi (`PlayerListPanel`):** oyundayken ayarların sağında kart: ad, KURUCU/SEN etiketi, ping (yeşil/sarı/kırmızı). Host için diğerlerinin yanında "Oyundan at" (iki basış, `NetworkManager.DisconnectClient` + sebep). Atılan/bağlantısı kopan istemci ana menüye dönüyor ve sebebi başlıkta görüyor (`MainMenu.WatchConnection`) - önceden ölü dünyada kalıyordu.
- **Görüş kırpma (`RouteCulling`, kendiliğinden kurulur):** rota modeli ve tabelalar (~38 bin renderer) 160 m'lik hücrelere ayrılıyor; yalnızca kameraya sis mesafesi ×1,25 + 60 m (260-1600 m) içindeki hücreler çiziliyor (`Renderer.forceRenderingOff`, başka scriptlerle çakışmıyor), kameranın uzak düzlemi de buna eşit. Probe: 40 bin renderer'ın 34,9 bini kapalı. Unity zaten görüş konisi dışını çizmiyor; bu, uzak hücreleri tamamen eliyor (otobüsün önü ve arkası boyunca yol kalıyor).
- **Bulunan ve düzeltilen hatalar:**
  - İstemci otobüsü sürerken (ya da elinde bavul/bardak varken) oyundan çıkarsa NGO o nesneleri yok ediyordu - otobüs sahneden siliniyordu. Sahnedeki ve otobüs prefablarındaki bütün ağ nesnelerinde `DontDestroyWithOwner`; `Vehicle` ve `PickupInteractable` ayrılan oyuncunun direksiyonunu/elindekini sunucuya geri veriyor.
  - Otobüs değişiminde sahnedeki otobüs `Despawn(true)` ile yok ediliyordu (NGO uyarısı; sonradan katılan istemcide hayalet otobüs riski). Artık `Despawn(false)` + kapatılıyor ("Bus (parked)"). Otobüsü önbelleğe alan 9 yer (trafik, yolcu, bagaj, yakıt pompası, TripManager) kapalı otobüsü bırakıp yenisini buluyor.
  - Trafik, değişimden sonra eski 13 m'lik otobüsün boyunu kullanıyordu; 16,6 m'lik amiral gemisinin ucuna çarpıp onu duraktan 13 m/s ile itiyordu (yolcular "geride kaldı", sinyal cezası). Düzeltildi; şerit aralığında da gerçek boy.
  - Otobüs duraktan ayrılınca terminal/durak modeli kalkıyor; orada kalan oyuncu boşluğa sonsuza dek düşüyordu. `PlayerController.CatchFall`: otobüsün 25 m altına inen ya da 6 s düşen oyuncu ön kapının yanına alınıyor (tost). Geliştirici "Konumu sıfırla" da artık (0,2,0) yerine otobüsün yanına.
  - Ayarlar menüsünde iki butonlu satır boş alanı doldurup devleşiyordu (`CreateButtonRow` esnek yükseklik 0).
  - Motor sesi kaynağı prefab doğarken klipsiz çalmaya çalışıyordu (uyarı); `playOnAwake` kapalı.
  - Eskimiş `RequireOwnership` RPC bayrakları `InvokePermission`'a çevrildi (derleme uyarısı yok).
- **Arayüz:** sol üst durum yazısı (arka plansız, üst çubuğun altına taşıyordu) karta dönüştü: seviye + kasa, XP çubuğu, memnuniyet/yolcu, ikram bekleyen, eldeki.
- Denenmedi: iki gerçek oyuncuyla (isim etiketi görüntüsü, ping, atma) - tek editör örneğinde ikinci istemci açılamıyor. Bilinen risk sürüyor: orijinden 58 km'de float hassasiyeti.
- **Geride kalan duraklar (`TripManager.Retire/TickRetired`):** otogar, mola yeri (kalabalığıyla), market/lastikçi/yakıt/galeri masası, polis noktası ve radar ayrılınca hemen silinmiyor; yerinde kalıyor ve kameranın çizim mesafesinin (`RouteCulling.Range` + 50 m) dışına çıkınca siliniyor (her peer kendi kamerasına göre). Aynı yere yeniden kurulan durak hemen değiştiriliyor. Altındaki binalar, son geride kalan da gidince geri geliyor. Probe: terminal ayrılınca yerinde, 3,5 km uzakta silindi.
- **Kamera çarpışması (`PlayerController.KeepCameraClear`):** üçüncü şahıs (yürürken ve sürüşte takip kamerası) pivottan kameraya küre atışı; ilk engelin önünde duruyor (oyuncunun kendisi, sürülen otobüs ve içindekiler hariç), anında yaklaşıp yavaşça açılıyor; altındaki zeminin en az 30 cm üstünde. Probe: -60° bakışta kamera zemin +0,3 m.
- Park edilen sahne otobüsü: yalnızca ilk değişimde bir kez oluşur (sonraki değişimlerde doğan prefablar `Despawn(true)` ile gerçekten silinir); kapalı nesne Update/çizim/fizik maliyeti taşımaz.

## Oyun testi düzeltmeleri (2026-10-03, batch kurulum + render probe ile doğrulandı, iki oyuncuyla test edilmedi)

- **Hayalet otobüs (çok oyunculu):** sahne otobüsü değişimde sunucuda `Despawn(false)` + kapatılıyordu, ama Netcode istemcilerde (ve geç katılanlarda) in-scene nesneyi despawn edip açık bırakıyor. İstemcinin `BaggageCompartment.Get`, `FindAnyObjectByType<TireSystem>` vb. aramaları bu hayaleti buluyordu (bagaj görünmüyor/konmuyor, ekstra otobüs). `Vehicle.OnNetworkDespawn` artık sahne otobüsünü her peer'da kapatıyor (oyun kapanırken değil).
- **Lastikçi minibüsü istemcide yoktu:** `service` değişkeni `vanPosition`'dan önce tanımlı; istemci minibüsü eski konumda kuruyordu. `vanPosition`/`vanForward` değişince de yeniden kuruluyor; spawn'da da bir kez.
- **Otogar üst üste:** sefer aynı otogarda yeniden başlayınca (otobüs değişimi) eski otogar "geride kalan" olarak görüş mesafesinde kalıyordu. `RebuildStopVisual` 80 m içindeki geride kalanları hemen siliyor.
- **Kadranlar:** modeldeki küme gözün 5 cm altına kadar çıkıyordu. `LowerGaugeCluster` kümeyi, ibreleri ve küme lambalarını üstü gözün 13 cm altına gelecek şekilde indiriyor (8 cm, 11 parça).
- **Motor kapağı yazısı:** arka firma yazısı kapağın üstüne düşüyorsa `SetupHatches` onu `EngineHatch`'e bağlıyor; kapakla kalkıyor.
- **Kabin ışığı:** `cabinIntensity` 1,6 → 0,9, LED şerit emisyonu 4 → 2,2.
- **Ayak sesi:** sinüs "bum" yerine alçak geçirgen gürültü darbesi (topuk + 45–70 ms sonra burun), dışarıda seyrek parlak çakıl taneleri; 8 varyant; ses 0,55 → 0,4 (yolcular 0,22).
- **Aynalar (probe):** 7 modelde iki ayna da doğru görüntü veriyor. Sol ayna sürücü gözünden A direğinin arkasında yarı yarıya kalıyor: model işi (sol kolu ~15-20 cm dışarı/öne uzatmak).
- Not: edit-mode render'da `Bus_Big` (sahne otobüsü) panosu düz boya rengi görünüyor, türetilmiş modellerde görünmüyor; oyunda doğrulanmadı.
- **Aynalar:** modeldeki simetrik yerlerinde (kol döndürme denendi, asimetrik göründüğü için kaldırıldı). `BusMirrors` artık dışbükey ayna gibi: kamera camın üstünde, otobüsün yanı boyunca geriye bakıyor; iki aynada da aynı açı (`viewAngle` 32° dikey), otobüsün yanı iç kenarda genişliğin `bodyShare` %20'si, `downTilt` 3,5° aşağı. Aynanın kendi kol/kafa/cam parçaları ayna kameralarında gizleniyor (`forceRenderingOff`, URP begin/endCameraRendering). Sol ayna koltuktan A direği ve trim arkasında kalıyor (5 noktanın 2'si görünür); kokpitte sola 10°→25° bakarken baş `PlayerController.mirrorLean` (22 cm öne, 22 cm merkeze) kadar yumuşakça eğiliyor - probe: 8 modelde 5/5 görünür. Ayna tarafına eğilmek işe yaramıyor (direğin iç tarafından, ön camdan görünüyor).
- **Trafik şerit değiştirme:** araçların yan konumu peer'lara 5 Hz geliyordu; gösterim 2 m/s ile hedefe gidip duruyor (it-dur), burun dönüşü bu adımlı farktan hesaplandığı için titriyordu (host dahil). `Car.across` (yan hız, 2 cm/s adım) senkronlanıyor; gösterim aradaki zamanda bu hızla ilerletip yumuşak takip ediyor, burun yumuşatılmış yan hızdan dönüyor. Yeniden kullanılan slottaki araç yana kaymıyor, ışınlanıyor.
- **Klavye/fare odağı (`UiFocus`):** tek yerden "metin kutusuna yazılıyor mu" (`Typing`) ve "fareyi alan bir menü açık mı" (`MenuOpen`: ana menü/lobi, ESC/geliştirici, galeri, yetenek ağacı, bilet, sefer raporu). Bütün oyun tuşları (oyuncu eylemleri, sürüş tuşları ve tekerlek/retarder, L, R, N, T, P, H), fareyle bakış ve menüye tıklamanın "sol tık" sayılması buna bakıyor; menü açıkken otobüsün gaz/direksiyonu bırakılıyor. İmleç her karede ona göre ayarlanıyor (oyunda ve menü yokken kilitli). T yalnızca oyunda ve başka menü yokken; ESC önce yetenek ağacını/bileti kapatıyor; ESC menüsü kapanınca alttaki rapor açık kalıyorsa imleç serbest kalıyor. Yeni menü eklenirse `UiFocus.MenuOpen`'a eklenmeli.
- **Etkileşim gövdeden geçmez:** camların collider'ı yok ve bazı tetikleyici kutular duvardan taşıyor; dışarıdan muavin/sürücü koltuğu, yolcu bileti vb. seçilebiliyordu. `PlayerController.OnMySideOfTheShell`: oyuncu kabindeyse (ayakları `BusInterior` hacminde, sürüyor ya da muavin koltuğunda) yalnızca hacmin içindeki hedefler, dışarıdaysa yalnızca dışarıdakiler. `BusInterior` hacmi tüm gövde kutusu (y 0,15'ten) olduğu için kapaklar, yakıt kapağı ve motor `Interactable.OnBusOutside` ile dış sayılıyor; bagaj bölmesi (R ile çıkarma, sol tıkla koyma) yalnızca dışarıdan. Sunucu da doğruluyor (`PlayerController.OfClient`, `InsideBusByPosition`): kapak aç/kapa ve bagaj koy/al dışarıdan ve 4,5 m içinde (bagajda ayrıca kapak açık), muavin ve sürücü koltuğu içeriden ve 3 m içinde. Probe (gerçek `FindAimedInteractable`): 8 senaryo doğru. İkram deposu orta kapının merdiveninde, içeriden kullanılıyor.
- **Otobüs başka oyuncu binince takılıyordu:** otobüsü süren makinede diğer oyuncunun CharacterController'ı açık ve konumu ağdan elle konuyor (`SyncRide`); otobüsün rigidbody'si ona sabit direk gibi çarpıyordu (koltuğa/zemine biraz gömülünce - aralıklı durma). Aynısı istemci sürerken kinematik bavullar ve istemcideki yolcular için de geçerliydi. `Vehicle.UpdateRiderCollisions` (her peer, 5 Hz): kabin hacmindeki uzak oyuncular (`!IsOwner`), istemcide yolcular ve bu makinede kinematik bavullar ile otobüsün katı collider'ları arasında `Physics.IgnoreCollision`; dışarıdakilerle çarpışma sürüyor, yerel oyuncu hiç dahil değil. Kütle merkezi/eylemsizlik elle ayarlı, alt nesne olarak eklenen oyuncu fiziği değiştirmez. İki oyuncuyla test edilmedi.
- **Ağ senkron denetimi (2026-10-03, derlendi, iki oyuncuyla test edilmedi):**
  - Sahiplik devrinde hız: otobüs önceki makinede kinematikti, yeni sahip onu hızsız alıyordu (sürücü inince/düşünce yolda çakılıyordu). `Vehicle.OnOwnershipChanged` gövdeye `netForwardSpeed` hızını veriyor.
  - Başkasının elindeki eşya: yalnızca tutanın makinesinde ele bağlı; diğerlerinde ağın gecikmeli dünya konumu (hareketli otobüste metrelerce geride). `PickupInteractable.LateUpdate` (DefaultExecutionOrder 1000, SyncRide'dan sonra) tutanın önüne koyuyor.
  - Ragdoll hareketli otobüste sıfır hızla düşüp arkaya uçuyordu; `KnockDownRpc` binilen otobüsün hızını ekliyor (sahibi `RideVehicle`, diğerleri `netRideBus`).
  - Saat: istemci bir saniyelik eski `netHour`'la karşılaştırıp yüksek zaman hızında geri sıçrıyordu; geldiği andan beri geçen süreyle ileri taşınmış değerle karşılaştırıyor.
  - Radyo: çalma listesi her makinede ayrı karıştırılıyordu (herkes başka şarkı duyuyordu). Kanal değişince sunucu `tunedAt` (ServerTime) ve `seed` paylaşıyor; her peer programı aynı tohumla kurup sunucu saatine göre o anki parça/saniyeden çalıyor (0,6 sn'den fazla kayarsa düzeltiyor); geç katılan da aynı yerden.
  - Kontrol edilip sorunsuz bulunanlar: oturan yolcular her peer'da koltuğa kilitli; ışınlamalar `NetworkTransform.Teleport`; geç katılanlar için durum NetworkVariable'larda (kapaklar, kapılar, bagaj, trafik, hava); sunucunun hız kontrolleri `netForwardSpeed` ile; elde tutulan eşyanın collider'ı kapalı.
  - Açık: geliştirici komutları (P) her istemciden çalışıyor; yolcuların küçük rastgele hareketleri (PassengerLife) her makinede farklı (kozmetik).
- **Otobüs değişimi otogarda (yeniden yazıldı):** otobüs değişince sefer baştan başlıyor, otogar yeniden kuruluyordu; `Ground` yalnızca o anki durağı yok sayıyordu, geride kalan eski otogarın platformunu zemin sanıp yenisini onun üstüne kuruyordu (her değişimde platform kadar yükseliyordu). Artık: `Ground` durak yerleştirirken seferin bütün yapılarını (durak, market, lastikçi, yakıt, galeri masası, geride kalanlar) ve her otobüsü yok sayıyor. Biniş sırasında (garaj ya da geliştirici menüsü) `ChangeBusAtTerminal`: gövde farklıysa `SwapBus` yeni otobüsün ön kapısını eskisinin kapısına hizalıyor, otogar yerinde kalıyor; `RestartBoarding` bavulları/yolcuları toplayıp `FillTerminal` (BeginBoarding'in yolcu kısmı) ile aynı otogarda yeni otobüse göre (koltuk, bölme, ücret) binişi yeniden başlatıyor. Sefer numarası artık geri sayılmıyor. Derlendi; Unity açık olduğu için play-mode testi yapılamadı.
- **Yan yazı kapının üstünden geçince:** `BusLivery.SplitOverDoors` (Start, çalışma anında - şirket adı profilden gelip uzunluğu değiştiği için): yan yazının düzleminde (yerel x/y) her yolcu kapısı kanadının dikdörtgeni (kapı kapalıyken, mesh köşelerinden; yazı düzlemine 25 cm'den yakın ve yazının çizgisini kesiyorsa). Gövdedeki yazı bu dikdörtgenleri çizmiyor (`_ClipMode` 1), kanada bağlı bir kopyası yalnızca kendi kanadının dikdörtgenini çiziyor (`_ClipMode` 2) - kapı kayınca o parça kapıyla gidiyor, kapanınca iki parça birleşiyor. Kırpma `PaintText3D` shader'ında nesne uzayında (MaterialPropertyBlock: `_ClipMode`, `_ClipCount`, `_ClipRects[4]`). `Paint` kopyaları da güncelliyor. Derlendi; shader ve görünüm Unity'de kontrol edilmedi.

## Yeni özellikler (2026-10-03, derlendi; Unity açık olduğu için oyunda/batch test edilmedi)

- **Geliştirici menüsü:** kart (1010) ekrandan (900) uzundu; `SettingsMenu.MakeScrollable` satırları kaydırılabilir listeye alıyor (ayarlar kartı da gerekirse). Çalışma anında eklenenler: "Karlı" hava, "Kaza/Arıza (ileride)", "Ara durak (ileride)", "Yolcu kaybolsun" (`DevCommands` sonuna 4 komut).
- **Kar ve buzlanma:** `Weather.Snowy`. Kar taneleri (yağmur malzemesiyle billboard), zeminde biriken kar `snowCover` (2 dk'da yağar, 5 dk'da erir) → `_MuavinSnow` (MuavinGround: üste bakan yüzler beyaz, mat, lekeli). `WorldEnvironment.RoadGrip` (kuru 1, ıslak 0,85, kar/buz 0,45) `Vehicle` lastik sürtünmesini ve yanal tutunmayı ölçekliyor; trafik kaygan yolda ~%65'e kadar yavaş; silecek ve farlar karda açılıyor.
- **Ara durak / biletsiz yolcu:** `StopKind.Roadside` (BusStop modeli, market/lastikçi/yakıt yok, tabela "DURAK"). Uzun bacakların bazılarında (`roadsideChance`) yolun %30–65'inde; 1–3 kişi `NpcFollower.ServerActivateForPickup` ile otobüs yanaşıp kapıyı açana kadar bekliyor, boş koltuğa oturuyor (bilet koltuğu 255). `Passenger.IsTicketless`: E "Bilet kes" (bilet kontrolüyle aynı yol, ücret raporda), kesilmezse "kontrol edilmeyen bilet". Geçilirse yolcular kalır; binemeyen deaktive.
- **Molada kaybolan:** `lostChance` ile bir yolcu mola noktasının 22–38 m ötesine gidip dönmüyor (`returnTime = MaxValue`); başında uyarı simgesi (120 m), yakında "Kayboldu! E ile çağır". E → `Passenger.CallBackServerRpc` → `NpcFollower.ServerComeBack`. Mola bitince hâlâ kayıpsa anons; bırakılırsa mevcut "geride kaldı" cezası.
- **Kaza / arıza:** `TripManager.Incident` (NV: tür, rota mesafesi, yanal konum) bacakların bazılarında (`incidentChance`) 600 m ileride. Kaza: bir şeridi kapatan iki araç + iki üçgen; arıza: emniyet şeridinde araç + üçgen; dörtlüler yanıp söner (`TrafficManager.BuildStandingCar`, katı collider). Trafik kaza şeridinde durup şerit değiştiriyor (`IncidentAhead`, `LaneFree`). 300 m geçince kalkıyor.
- **Harita:** `RouteMap` - Tab: sol altta yuvarlak mini harita (bakış yönü yukarı, 650 m, yol/sıradaki durak/olay/oyuncular; açık/kapalı PlayerPrefs `Settings.Minimap`); O: büyük harita (tüm rota, kalkış/mola/varış - `TripManager` NV `originRoute/restStopRoute/destinationRoute`, durak, olay, otobüs oku, oyuncu adları). Yalnızca sabit rotada.
- **Mikrofonla anons (N basılı):** `CabinVoice` mikrofonu 16 kHz'e indirip µ-law (16 KB/sn), 100 ms parçalar `PlayerNetInfo.VoiceRpc` (SendTo.NotMe) → otobüs kabinindeki hoparlör (yüksek/alçak geçiren + hafif distorsiyon, 125 ms tampon, en çok 1,5 sn birikme). Radyo konuşma sırasında %30. Basınca zil + yolcuların "anonsu duydu" etkisi (`RequestCabinAnnouncement(voice: true)`, yazı yok). Mikrofon yoksa eski hazır anons.
- **Boya ve logo:** `LiveryStyle` (PlayerPrefs; özel boya, şekil: daire/kare/kalkan/yıldız/altıgen/elmas, harf ve zemin rengi, en çok 3 harf). `LiveryEditor` garajdan "Boya / Logo" (HSV kaydırıcı, 12 hazır renk, canlı önizleme; Vazgeç/ESC geri alır). `BusLivery` NV'leri host'unkini herkese yayıyor; boya `BusLook.Apply` (özel renk > katalog > model), logo her şirket adının önünde (arka yazınınki motor kapağıyla). Misafir kaydeder, kendi kurduğu oyunda görünür.
- **Steam ile katılma:** `Packages/manifest.json`'a Steamworks.NET (2025.164.1, git); proje kökünde `steam_appid.txt` (480 Spacewar); build'de exe yanına `SteamBuildPostprocess` koyuyor. `SteamHub`: Steam açıksa başlar; "Steam ile oda kur" (arkadaşlara açık lobi, kod panoya), davet (ESC menüsü butonu / Shift+Tab), oyundayken Steam'den daveti kabul / "Oyuna katıl", lobide "Steam oda kodu" ile katıl, `+connect_lobby`. Oyun `SteamTransport` (SteamNetworkingSockets P2P, Valve relay) üzerinden; LAN yolları `UseLanTransport` ile UnityTransport'a dönüyor. 480 ile oyun kapalıyken gelen davet Spacewar'ı açar - davetler oyun açıkken kabul edilmeli.

## Oyun testi düzeltmeleri 2 (2026-10-03, derlendi; kadranlar ve kapı yazısı render probe ile doğrulandı, diğerleri oyunda test edilmedi)

- **Bildirimler:** `TripHud` tek kuyruk yerine en çok 3 üst üste kart (en eski üstte). Aynı yazı ekrandaysa süresi uzar, kuyruktaysa eklenmez; kuyrukta en çok 6 (eskisi düşer), 10 sn'den eski olanlar atlanır; kart 4 sn (bekleyen varsa 2,4 sn); zil en sık 0,7 sn'de bir. Yanaşma ipucu 4 sn yerine 7 sn'de bir.
- **Kadranlar direksiyonun içindeydi:** `PlayerSceneSetup.LowerGaugeCluster` 8 cm indirdikten sonra direksiyon simidinin üstüyle aynı yükseklikte kalıyorsa kümeyi simidin ön kenarının 2 cm önüne kadar öne (yerel -X) alıyor (sahnede 15 cm). Sahne yeniden kuruldu.
- **Kapıdaki yazı:** kırpma artık dünya uzayından (`_ClipWorldToText` = yazı düzleminin worldToLocal matrisi, `BusLivery.UpdateClipPlanes` her LateUpdate'te) - static batching mesh'leri birleştirince nesne uzayı bozuluyordu. `RectIn` yazının uzanabileceği mesafe dışındaki kapıları (4,5 m / ölçek) almıyor. `BusInterior.PrepareDoors` kanat genişliğini ölçerken kanattaki yazı kopyasını saymıyor; `PoseDoors` dizi uzunlukları uyuşmazsa çıkıyor (Editor.log'daki IndexOutOfRange).
- **Uyarı üçgenleri:** kendi ışığı yok (emisyon siyah); `TripManager.ReflectHeadlights` her otobüsün farı (`BusExteriorLights.HeadlightLevel`) huzmesinde, yakında ve yüzü otobüse dönükse kırmızı parlıyor (retroreflektör taklidi).
- **Yolda otobüs değişimi (geliştirici menüsü):** gövde farklıysa `SwapBusOnTheRoad`: konum/hız/sürücü/yakıt, içerideki oyuncuların yerel konumları ve oturan yolcuların koltukları kaydediliyor; eski otobüs despawn, yenisi kapısı hizalı spawn, hız (`Vehicle.ServerCarrySpeed`) ve yakıt aktarılıyor, yolcular `NpcFollower.ServerReseat` ile aynı (yoksa boş) koltuğa, bavullar `BaggagePickup.ServerRestowAfterSwap` ile aynı/boş bölmeye (yer yoksa park), oyuncular `PlayerController.MoveIntoBusOwnerRpc` ile yeni otobüse, sürücü `Vehicle.ServerTakeDriver` ile direksiyona. Sığmayan koltuk/bavul anons ediliyor. Biniş sırasında eski yol (`ChangeBusAtTerminal`), gövde aynıysa yalnızca `ServerSetBusModel`.

## Ankara - Eskişehir güzergâhı ve kayan dünya orijini (2026-10-03, batch kurulum + edit-mode probe; oyunda sürülmedi, iki oyuncuyla denenmedi)

- **Model:** `Assets/Models/environment/AnkaraEskisehir/AnkaraEskisehir_P1..P4B_Road.glb` (+ .json; Blender'dan, OSM + Copernicus). Her bölümün orijini kendi başında. `PlayerSceneSetup.SetupRoutes` → `BuildRoute`: bölümleri merkez çizgilerine göre uç uca diziyor (birleşim boşluğu 0,00 m), collider, binalar (bölüm başına `RouteBuildings`, yerleşimler kendi uzayında), `Assets/Routes/<ad>.asset` (`RoutePath`: merkez çizgisi rota uzayında, genişlik, `townUntil`, çerçeveler). Birleşimler: 13,942 / 72,151 / 132,660 / 179,162 km; toplam 225,66 km. Modeller Unity'de 180° dönük gelir (+X batı, +Z güney) - büyük harita bunu düzeltiyor (Kırıkkale'de de).
- **Terrain_Far:** bölümlerin kaba uzak arazisi yarmada yolun üstüne çıkıyordu. `SinkFarTerrain`: yola 700 m'ye kadar yakın uzun üçgenler ~100 m'ye bölünüyor, yakın zeminin (rotanın collider'ları) üstündeki köşeler onun 2 m altına indiriliyor; kopya `AnkaraEskisehir/Generated/*_TerrainFar.asset`.
- **İki güzergâh:** sahnede `Routes` (`RouteSet`): Kırıkkale (0) ve Eskişehir (1); aktif olmayanın kökü kapalı (Ankara civarında üst üste biniyorlar). `TripManager.Line.route`; yeni hatlar Sincan (13,8 km, Sv1), Polatlı (71,9, Sv5, mola 38), Sivrihisar (132,4, Sv7, mola 72,5), Eskişehir (225, Sv8, mola 112). `routeIndex` NV → her peer `RouteSet.Activate`. Rapor ekranında hatlar güzergâha göre gruplu. Otobüs prefabları artık rota taşımıyor (`fixedRoute` boş), `RoadGenerator` rotayı `RouteSet.ActivePath`'ten alıyor (`RouteSet.Version` değişince yeniden kurar).
- **Kayan orijin (`WorldOrigin`):** 225 km'de float 1,5 cm adımlara düşer. Dünya "rota uzayında"; her peer `Offset` kadar kaydırılmış çiziyor. Eskişehir rotası ~28 km'lik 8 çerçeveye bölünmüş (ilk çerçevenin orijini 0, diğerleri kendi bölgesinin ortasında, 1024 m adımda); hiçbir nokta kendi çerçeve orijininden 26 km'den uzak değil (Kırıkkale tek çerçeve, değişmedi). Otobüsü süren peer (`RoadGenerator.KeepFrame`, sahip ve fizik onda, >3 m/sn) sonraki çerçevenin başını 300 m geçince `ShiftFrame`: otobüsü dünya ile birlikte kaydırır (`NetworkTransform.Teleport`), `WorldOrigin.MoveTo` herkesi taşır, `netFrame` NV (rota<<8|çerçeve) yazar; diğer peer'lar NV değişince aynı çerçeveye geçer (otobüsün ışınlanmasıyla aynı ağ güncellemesinde). Otobüsü yerleştirme (`PlaceBusOwnerRpc`) rota uzayında + rota indeksi ile.
  - `WorldOrigin.Shifted` dinleyenleri: RouteSet (kök), TripManager (durak/radar/çevirme/olay görselleri, emekliler, `departurePoint`/`lastBusPosition`), PlayerController (yürüyen sahip), NpcFollower (sunucu: aktif olanlar + hedefleri), PickupInteractable (sahibi, yerde duranlar), TrafficManager (gösterilen araçlar, gövdeler doğrudan), RouteSigns, RouteBuildings (sınırlar), RoadsideGrass (matrisler), RouteCulling (hücreler), StreetLights (lamba başları, koniler), BusInterior (`lastRidePosition`), BusSkid (izler), TireSystem (servis aracı), PoliceOfficer.
  - Ağdan giden konumlar rota uzayında: TripManager `stopPosition/radarPosition/policePosition`, TireSystem `vanPosition`, BusFuel `hoseAnchor` + `PumpServerRpc`, `ShopServiceServerRpc`, PlayerController `Teleport/LeaveBus/MoveIntoBus/KnockDown` RPC'leri, `ImpactClientRpc`.
  - Shader'lar: `_MuavinRouteShift` (Offset mod 15360 m - bütün zemin dokularının ve gürültünün tam katı) → `MuavinGroundUV`, pencere ışıkları ve bitki salınımı rota uzayında; kaymada desen zıplamaz.
  - `RouteSet.Changed` dinleyenleri: RouteSigns (yeniden kurar, sadece o güzergâhın hatları), RouteCulling (yeniden tarar), StreetLights (yeniden tarar), RoadsideGrass, TrafficManager (araçları sıfırlar), RoadGenerator (frame yazar/izler).
  - Geç katılan: oyuncu otobüs başlangıçtan 100 m'den uzaksa kapının yanında doğuyor (`NetworkGameManager`).
- **Yeni zemin malzemeleri:** `Ground_Soil`, `Ground_Field`, `Ground_Forest`, `Ground_Urban` (RouteSurfaces takası; Eskişehir modellerinin arazi örtüsü).
- **Geliştirici menüsü:** "10 km ileri" (`ServerDevSkipAhead`, öndeki durağı geçmez) ve "Diğer güzergâh" (`ServerDevOtherRoute`: diğer rotanın en uzun hattıyla yeni sefer, seviyeye bakmaz).
- **Doğrulanan (edit-mode probe):** her çerçevede yol merkez çizgisinin altında Road_Asphalt (+0,00 m); çerçeve geçişinde otobüs aynı km'de, şeritte kalıyor, kök doğru yerde; Kırıkkale'ye dönüşte orijin 0. **Denenmedi:** oyunda sürüş ve çerçeve geçişi (play mode), iki oyuncuyla geçiş anı, Eskişehir hatlarının durak/mola yerleşimi.

## Kırıkkale güzergâhı v2 modeli (2026-10-03, batch kurulum + play-mode probe)

- `RouteModelPath` → `Assets/Models/environment/AnkaraKirikkale_Road_v2.glb` (aynı yol, aynı orijin; ek şeritler, köprüler, tüneller, üst geçitler, bağlantı yolları; notları `AnkaraKirikkale_Road_v2.json`). Merkez çizgisi aynı (9327 nokta, 74,4 km). Eski `AnkaraKirikkale_Road.glb` projede duruyor, kullanılmıyor.
- Yeni collider'lar: `Road_Lane_Add_R/L`, `Median_Shared`, `Median_Barrier_Shared`. Köprü/üst geçit/rampa yalnızca görsel (başka yollar; zemin ışınları onlara takılmasın).
- **Durak konmayan kesimler (`RoutePath.noStops`):** kurulumda `NoStopStretches` modelin ek sağ şeridi, rampaları, üst geçit ayak/şevleri, köprü tabliyeleri ve tünellerinden (sağdaki durak şeridine +5..+50 m giren köşeler, ±45 m) hesaplıyor - Kırıkkale'de 26 kesim. `TripManager.PlaceStopAhead` hedef bu kesimlerdeyse ileri alıyor (700 m'ye kadar, gerisi otobüsün arkasında kalıyorsa ne kadar gerekirse). Hasanoğlan ve Elmadağ molası 16,5/20 km'den 15,5 km'ye alındı (16–28,5 km ek şerit). Kalkış otogarı (km 0,04) ek şeridin başında kalıyor - bilerek bırakıldı.
- Play-mode probe: sefer başladı, otogar kuruldu, hata yok; hatların mola/varış noktaları serbest kesimlerde.

## Eskişehir modelleri ayrıntılı sürüm + ek şerit (2026-10-03, batch kurulum + play-mode probe)

- `AnkaraEskisehir_P1..P4B_Road.glb/json` yerinde güncellendi (aynı dosyalar): ek şerit, köprü, tünel, üst geçit, rampa. Kurulum aynı (birleşimler yine 0,00 m, 8 çerçeve).
- **Ek şerit artık "durak yok" değil:** P2'de sağ ek şerit neredeyse bölümün tamamında (17,4–69,5 km) - durakları atlatmak Polatlı molasını 69 km'ye itiyordu. `RoutePath.addedLaneRight` (kurulumda `Road_Lane_Add_R` geometrisinden, uçlardaki 90 m daralma hariç; rota başında/sonunda daralma yok) + `addedLaneWidth` 3 m. `RoadGenerator.RightEdgeAt/RightEdgeAhead`: yolun sağ kenarı orada 3 m dışarıda - duraklar/otogar (otobüs ek şeride yanaşır), işaretler, radar, çevirme, arızalı araç, başlangıçta ekip noktası bu kenara göre. Daralma kesimleri ve rampa/köprü/tünel/üst geçitler `noStops`'ta kalıyor (Kırıkkale 36, Eskişehir 67 kesim).
- Kırıkkale kalkış otogarı artık ek şeritte (kapı merkezden 8,7 m, kenar 9). Probe: iki rota da hatasız başladı; Eskişehir'de 6×10 km atlama, 2 çerçeve geçişi, hata yok. Polatlı molası 38,3 km'ye, Eskişehir varışı 225,15 km'ye kaydı (ek şerit daralması/rampa).

## Düzeltme: "Steam kapalı" (2026-10-03)

- Steam bağlanıyordu (Player.log: "... olarak bağlı"), ama `SteamHub` sahne yüklendikten sonra (AfterSceneLoad) kuruluyordu; çok oyunculu menünün Steam satırı ondan önce kurulup "Steam kapalı" yazıyor ve düğmeleri kapatıyordu, bir daha bakmıyordu. `SteamHub.Create` artık BeforeSceneLoad; `MultiplayerMenu.RefreshSteamRow` her karede durumu takip ediyor.
- `BusLivery` logo rozeti: quad'ın collider'ı `DestroyImmediate` ile (Destroy kare sonunu beklerken otobüsün Rigidbody'sine konkav MeshCollider olarak takılıp hata yazıyordu).

## Oyun testi 3: modifiye, hız sınırı, kayma, ikram, valiz, harita, direksiyon (2026-10-04)

- **Hız sınırı yok:** `Vehicle.TopSpeed` artık yalnızca patlak lastik / motor arızası sınırı; katalog `topKmh` ve 150 km/s sınırlayıcı kalktı (azami hızı güç, vites ve hava direnci belirler; `maxSpeed` sadece direksiyon/sabitleyici referansı). Hız sabitleyici de sınırsız.
- **Kayma:** `WorldEnvironment.RoadGrip` ıslak 0,95 (0,85'ti), kar 0,72 (0,45'ti); yanal tutunma en kötü %80 (%55'ti). Trafiğin kaygan yol yavaşlaması aynı aralığa göre.
- **Valiz arkadaşta kayboluyordu:** iki kopyalı build testiyle bulundu (`-muavintest host/client`). Otobüs değiştikten sonra katılan istemcide sahnenin eski otobüsü hiç spawn olmuyor, despawn da olmuyor → aktif "hayalet" kalıyordu; `BaggageCompartment.Get` önce onun bölmesini buluyor, istemcinin koyduğu valiz hayalet otobüste çiziliyordu. `Vehicle.ParkIfGhost`: istemci içerideyken (oyuncusu spawn) spawn olmamış sahne otobüsünü kapatır; `BaggageCompartment.Get` spawn olmuş otobüsün bölmesini tercih eder.
- **İkram deposu bazı otobüslerde yoktu:** depo Bus_Big'e göre sabit noktadaydı; galley Midi/SuperLux/Flagship'te başka yerde → duvar/merdiven içinde. `SetupRefreshmentDepot` artık galley'nin ön ucuna göre (`galleyFront - 0,03`).
- **İkram titremesi:** hedef seçimi "yapışkan" (`StillAimedAt`, 8 cm'lik küre ışın): kafa sallanması/yolculuk sarsıntısı hedefi yan yana makineler arasında oynatmıyor.
- **İstenmeden ikram:** `Passenger.TryOffer` - elinde ikramla oturan yolcuya E: çoğu alır (+9 memnuniyet × dolu oran × 0,6^kaçıncı), bazıları o ikramı sevmez (yolcu+ikram karması, %22), 90 sn içinde ikincisini almaz, yarım bardağı almaz; reddedilen elde kalır, ceza yok. İstenen ikram öncelikli.
- **Karakter hareketi:** yürüme 4,2 / koşu 6,6 / çömelme 2,1 m/s (5/8/2,5'ti), ivme 9, yavaşlama 13 m/s², havada %25 kontrol (`planarVelocity`), zıplama 0,9 m, TPS dönüşü 7.
- **Direksiyon dokusu:** modellerin direksiyonu UV'siz halka (Bus_Dash) - `WrapSteeringWheel` mesh kopyasına UV (çevre × 10, tüp), `Bus_SteeringLeather` (prosedürel deri: tane, avuç bandında delikler, iç dikiş; `Assets/Textures/Bus/SteeringLeather*.png`). Modelin kendi UV'si ve malzemesi varsa dokunmaz.
- **Ön cam ayrıldı:** `SplitWindshield` öne bakan cam üçgenlerini `Bus_Glass_Windshield`'e ayırır (cam filmi sürücü görüşünü kapatmasın); `SetupWindscreen` ve yazı yüksekliği onu da hesaba katar.
- **Modifiye (garaj → "Modifiye"):** `BusMods` (kategori/seçenek/fiyat, otobüs başına takılı set + alınmışlar PlayerPrefs `Mods.<id>`, `Mods.<id>.Owned0-3`; SaveVault artık bunları ve `Livery.*`'ı da dosyaya yazıyor), `ModMenu` (◀ ▶ gez, seferdeki otobüste canlı önizleme, ilk takışta satın al, sonra ücretsiz değiştir; sadece host). Senkron: `BusLivery.mods` NV (ulong, 4 bit/kategori) → `BusModsVisual.Apply` her peer'da + `Vehicle.Mods`. Etkiler: motor yazılımı güç ×1,12/×1,25 (yakıt ×1,04/×1,1 + gücün kendisi), süspansiyon sportif (anti-roll ×1,9, konfor -%8) / körük (×1,3, konfor +%15), jant rengi (krom/mat siyah/beyaz/altın, Bus_Rim), farlar (xenon/LED: renk + parlaklık), tavan ambiyans LED'i (Bus_CeilingLight_LED, gece motor çalışırken), cam filmi (Bus_Glass, ön cam ve ön kapı hariç), korna (standart / derin üçlü havalı / melodili). Aksesuarlar (güneşlik, ön koruma demiri, tavan kornaları, çamurluk lastikleri, nazar/tespih - sallanır, `BusCharmSway`) `Assets/Models/equipments/BusModParts.glb` gelince (`BusLivery.modParts`), gövde ölçüsüne göre yerleşir; yokken menüde "model bekleniyor".
- **Harita:** (1) Yolun üstüne çıkan yakın zemin / üst geçit şevi: `SinkUnderRoad` (Ground, Ground_Fill, Overpass_Embankments) yolun (Road_*, Median*) altında kalan ve üstüne çıkan köşeleri yolun 6 cm altına indirir, collider'ı da günceller. Terrain_Far: yakın zeminin tamamen örttüğü üçgenler atılıyor (yarmada yolun üstünden geçen üçgenler). Rampalar (başka yollar) bilerek dokunulmadı. (2) Otogar-yol boşluğu: ek şeritle 9 m'ye kayan Kırıkkale otogarının önünde modelde zemin deliği vardı; `TripManager.AddCurbApron` her durağın önüne yol kenarından peron altına beton şerit (üstü yolun 2 cm altında, collider'lı).
- **Model promptları:** `muavin-sim-assets/PROMPTS_2026-10-04_modifiye_direksiyon_otobus.md` (direksiyon, BusModParts, 4 yeni otobüs tarzı).

## Çok oyunculuda ön tekerler (2026-10-04, iki kopyalı build testiyle doğrulandı)

- **Diğer oyuncuda ön tekerler dönmüyordu:** sürmeyen peer'da `VehicleWheel.SetRemoteState` direksiyonu her adımda 0 yapıyordu. Artık senkron `netSteer` yumuşatılarak (`Vehicle.remoteSteer`) uygulanıyor. Test: host, istemcinin -23,8..+23,8° direksiyonunu birebir gösteriyor.
- **Sürende yalpa:** teker dönme ekseni ilk görüşte fizik gövdesinin dönüşünden hesaplanıyordu; otobüsü ağdan alan makinede gövde dönüşü o an eskiydi, eksen çarpık kalıyor ve teker dönerken yalpalıyordu (aks boyunca kalınlık 0,30 m yerine 0,33-0,44). Eksen artık otobüsün çizilen dönüşünden (`bus.transform.forward`). Test: sürende duruşta, direksiyonda, 27 km/s'te kalınlık sabit 0,30.
- Test aracı notu: kapılar açıkken gaz kesiliyor (kapı kilidi) - otomasyonla sürüşte önce kapı kapatılmalı.

## Elektrikli otobüs ve şarj ünitesi (2026-10-04, batch kurulum + play-mode probe; oyunda sürülmedi)

- **Yeni otobüs:** `BusCatalog` sonuna `electric` ("Elektrikli Şehirlerarası", `Bus_Electric.glb`, index 7 - kayıt id'leri değişmesin diye sona eklendi). 28 koltuk, 3 bagaj, 400 hp, 100 km/s, 110.000 TL, seviye 7, konfor 1,2, dayanıklılık 1,6. `Spec.electric = true`; `tankLiters` = batarya (320 kWh). Galeri artık fiyata göre sıralı (`BusCatalog.DisplayOrder`); "Depo / batarya" çubuğu menzile, "Yakıt verimi" 100 km maliyetine göre.
- **Model düzeltmesi:** `Bus_Electric.glb`'de şarj soketi solda ve gövdeye dönük çıktı. `.glb` JSON'unda `FuelFlap`/`FuelCap`/`Point_FuelInlet` sağa (kapı tarafı, z=4,0 arka teker arkası) taşındı, kapak 180° döndü. Kaynak `.blend` için prompt yazıldı (aşağıda); yeniden dışa aktarılırsa düzeltme oradan gelmeli.
- **Batarya (`BusFuel`, elektrikliyse):** çekiş gücü/0,9 + 4 kW yardımcı yük, ×1,6 oyun ölçeği → sabit 90'da ~116 kWh/100 km (~275 km menzil). Motor rölantide çekmez. Fren/retarder'da rejenerasyon: kaybedilen kinetik gücün %60'ı (en çok 200 kW). Fiyat 1,5 TL/kWh → ~174 TL/100 km (dizel ~336). Şarj 3 kWh/sn, %80'den sonra doğrusal olarak %30'a düşer: %30→%100 89 sn (probe), boştan dolu ~2 dk (dizel ~20 sn). Yolda biterse L: mobil şarj, 80 sn, 50 kWh, 250 TL + 50 × 1,5 × 1,5.
- **Şarj ünitesi:** `TripManager.BuildCharger` her yakıt istasyonunun yanına (`chargerLocal` = pompa uzayında (-3,6, 0, 0), otobüs tarafı). `FuelPump` `charger` kipinde; dizel otobüs şarj ünitesini, elektrikli pompayı kullanamaz (uyarı). Ekranı `HAZIR` / `%62 · 40 sn` / `DOLU`. Model: `Assets/Models/stops/EvCharger.glb` (`Point_CableAnchor`, `Connector_Resting`, `Point_ScreenText`), yoksa yer tutucu kabin. Fiş: `Assets/Models/equipments/ChargeConnector.glb` (`Point_CableAttach`, `Point_Plug`), yoksa yer tutucu; kablo 5 cm.
- **Diğer:** egzoz dumanı ve `Exhaust_Pipe` elektrikliyde yok (`BusExhaust`); motor sesi neredeyse sessiz ince vızıltı (Voice: clatter/growl/exhaust 0, loudness 0,3). HUD "Batarya %X (Y kWh)", frende "rejeneratif fren". Yolda otobüs değişince yakıt dizel↔elektrik arasında oranla taşınır. Şanzıman (12 vites AMT) ve motor arızaları dizelinkiyle aynı kaldı.
- **Probe sonucu:** dizel pompa elektrikliye tabanca vermiyor; şarj fişi alındı/takıldı/çıkarıldı/asıldı; 3,04 kWh/sn; tahmin 89 sn = gerçek 89 sn; 224 kWh için 336 TL rapora yazıldı. `-nographics` ile play-mode'da URP render çöküşü oluyor (oyunla ilgisiz) - probe'u grafikli batch (`-batchmode`, `-nographics` olmadan) çalıştır.
- **Model promptları:** `muavin-sim-assets/PROMPTS_2026-10-04_elektrikli_sarj.md` (şarj ünitesi, şarj fişi, Bus_Electric soket düzeltmesi).

## Yeni otobüsler: Minibüs, Retro 80'ler, Panorama + modifiye aksesuarları (2026-10-04, batch kurulum + play-mode probe ve ekran görüntüleri; oyunda sürülmedi)

- **Katalog (index 8-10, sona eklendi):** `minibus` (Bus_Minibus, 7,4 m, 15 koltuk, 1 bagaj, 165 hp, 90 L, yakıt ×0,55, 9.000 TL, seviye 1), `retro80` (Bus_Retro80, 28 koltuk, 270 hp, yakıt ×1,3, dayanıklılık 0,45, keyif +0,8/dk, bahşiş ×1,25, 32.000 TL, seviye 3), `panorama` (Bus_Panorama, 3 dingil, 28 koltuk, 480 hp, 115 km/s, konfor 1,5, bilet ×1,25, bahşiş ×1,5, 190.000 TL, seviye 10). Galeri satır aralığı otobüs sayısına göre daralıyor (11 satır kartın altına sığar).
- **Minibüs modeli 02:37'de yeniden geldi** (orijin, kapılar, koltuk numaraları düzelmiş). Kalan sorun: orta kapının basamak boşluğu `Int_Floors`'ta kapının ~0,6 m arkasında; kapı önü 0,67 m düz taban. Genel yedek çözüm `SetupBusInterior`'da: yolcu kapısında içeride basamak yoksa ve taban 0,42 m'den yüksekse kapının altına, gövdenin dışına 30 cm'lik bir basamak plakası (`DoorStep`, `Bus_DoorStep`, yarı yükseklikte, collider'lı). Probe: oyuncu dışarıdan basamak plakasına, oradan 0,67 m tabana ve koridora yürüyebildi. Model prompt'u yazıldı (`PROMPTS_2026-10-04_elektrikli_sarj.md` 4. madde); model düzelince plaka kendiliğinden kalkar.
- **Modifiye aksesuarları bağlandı:** `BusModParts.glb` `Assets/Models/busses/`'tan `Assets/Models/equipments/`'a taşındı (kod oradan okuyor). Hata düzeltildi: `BusModsVisual.BodyBounds` renderer'ların dünya AABB'sinden hesaplıyordu; otobüs eğik durunca kutu şişiyor, güneşlik/koruma demiri otobüs boyunda çubuk oluyor, çamurluk lastikleri 6 m yana kayıyordu. Artık mesh'lerin kendi sınırlarından. Probe (minibüs, retro80, panorama, coach, elektrikli): güneşlik ön camın üstünde, koruma demiri tamponda, tavan kornaları önde, çamurluklar arka teker arkasında gövde kenarında (±1,15), nazar ön camın üstünde sallanıyor.

## Şarj modelleri bağlandı, yakıt istasyonu gömülüydü (2026-10-04, batch kurulum + play-mode probe ve ekran görüntüleri)

- **Modeller geldi:** `Assets/Models/stops/EvCharger.glb` (yer tutucunun yerine; ekran yazısı `Point_ScreenText`'te), `Assets/Models/equipments/ChargeConnector.glb` (elde ve sokette), `Bus_Electric.glb` (soket kaynakta da sağda), `Bus_Minibus.glb` (orta kapı basamak boşluğu kapının içinde: 0,32 → 0,50 → 0,67). Minibüste kapı altı basamak plakası artık kurulmuyor (yedek çözüm kodda duruyor). Probe: fiş alındı/takıldı/şarj/asıldı; ekran "%34 / 86 sn"; oyuncu minibüse orta kapıdan bindi.
- **Yakıt istasyonu terminal peronuna 0,83 m gömülüydü (eski hata):** `BuildFuelStation` terminal modeli kurulmadan çalışıyordu; `Ground` peronu görmeyip ek şeridin yol yüzeyine oturtuyordu. Artık `RebuildStopVisual`'da durak modeli kurulduktan sonra (`Physics.SyncTransforms` ile) - istasyon peron üstünde.
- **Şarj ünitesinin yeri:** `ClearChargerSpot` - `chargerLocal`'da ya da ekranın önünde bir şey varsa (collider, ya da modelin ince uzun bir parçası: kolon, direk, tabela; ince zemin döşemeleri sayılmaz) sırayla 0,6 m otobüse doğru ve 0,9 m geriye dener; sonra kendi zeminine oturur. Büyük otogarda `Column_Front_4` ekranın önündeydi; ünite (-4,2, 0, 0,9)'a kaydı.

## Direksiyon, sağ tık zoom, yağmur, elektrik sesi; Minibüs ve Panorama kaldırıldı (2026-10-04, batch kurulum + play-mode probe; oyunda sürülmedi)

- **Gaz direksiyonu kısıyordu:** Move kompoziti (WASD, "Dpad") normalize ediyor - A+W (-0,71, 0,71) geliyordu, her hızda kilit %29 azalıyordu. `Vehicle.OnDriveInput` girdiyi kareye geri açıyor (analog çubukta da daire→kare).
- **Direksiyon yumuşak başlıyor:** `steerSmoothed` artık sabit hızla değil, hızı kademeli artan bir dönüşle (`steerTurnRate`, `steerRateRise` 3,5/s², oran en çok 1,5 içe / 2,6 dönüş, hedefe yaklaşınca yavaşlar). Probe: tuştan sonra 0,1 sn 0,1°, 0,3 sn 2,3°, 0,6 sn 12°.
- **Sağ tık zoom:** `PlayerController.UpdateZoom` - sağ tık basılıyken görüş %75 (60°→45°), 0,2 sn geçiş; sürüşte hızla açılan görüşün üstüne çarpan olarak.
- **Yağmur otobüse giriyordu:** parçacıklar (17 m/sn, düşük kalite çarpışma) 15 cm'lik tavan collider'ından geçiyordu. `WorldEnvironment.KeepOutOfBuses` kameraya yakın otobüslerin iç hacmine giren yağmur/kar parçacıklarını her kare siliyor. Probe: ~6500 damladan otobüs içinde 0-2.
- **Ön cam damlaları camın içindeydi:** damlalar camın ortalama düz düzlemine konuyordu; kavisli camda düzlem ortada camın gerisinde. `SetupWindscreen` artık camın gerçek yüzeyini 24×16 ızgarada ölçüyor (`WindscreenRain.depth`), damlalar yüzeye oturuyor, camın olmadığı köşelere düşmüyor. Ayrıca yalnızca en öndeki cam alınıyor (ön yüzeyden 2 m) - Retro80'de içerideki öne bakan camlar düzlemi otobüsün 3 m içine çekiyordu.
- **Elektrikli otobüs sesi:** `VehicleEngineAudio.UpdateElectric` - dizel katmanları (V8, egzoz, hırıltı, tıkırtı, turbo, vites havası, marş) tamamen kapalı; motor + invertör vızıltısı (190 Hz ve harmonikler, 1330 Hz invertör) perdesi hızla (0,3 + km/s / 75), sesi çekişte ve frende (rejenerasyon) artar; dururken hafif pompa/klima uğultusu; açılışta iki notalı yumuşak zil.
- **Minibüs ve Panorama kaldırıldı:** katalog satırları, `.glb`, prefab, malzeme klasörleri ve üretilmiş cam mesh'leri silindi; kapı altı basamak plakası yedeği de kaldırıldı. Kayıtta bu id'ler varsa `Fleet` onları yok sayar (aktif otobüs ilk otobüse düşer). Katalog: index 7 `electric`, 8 `retro80`. Trafikteki `Traffic_Minibus` ayrı, duruyor.

## Yeni içerik: otogar esnafı, ikram arabası, otoyol gişesi, traktör/ambulans/polis, mola tesisi eklentileri (2026-10-04, batch kurulum + play-mode probe ve ekran görüntüleri; oyunda oynanmadı)

- **Modeller:** `stops/TerminalVendors.glb`, `stops/RestStopExtras.glb`, `environment/TollPlaza.glb`, `equipments/ServiceTrolley.glb`, `vehicles/traffic/Traffic_Tractor|Ambulance|PoliceCar.glb`.
- **Otogar esnafı (`TripManager.BuildVendors`, prefab uzayında):** simit arabası (-9, 4.4), çay ocağı (-31.5, 7.7), büfe (31.5, 7.6), önleri bekleme alanına (yaw 180). Her birinde satıcı (`RestStopCrowd.SpawnPerson`), arabada/ocakta bazen müşteri; katı kutu collider. `VendorStall` (yeni): çay ocağı E → elde çay (10 TL, galerininki gibi yolcuya verilir), simit arabası E → simit (15 TL), çeşme → su. Büfe `MarketStand` → otogarda da ikram kolisi alınır. Hepsi `stopExtras` altında (TripManager'ın NetworkObject'i), kaydırma/silme listelerinde.
- **Mola tesisi (`BuildRestStopExtras`):** iki çay bahçesi takımı (14.6, 10.4) ve (14.6, 13.3), çeşme (-19.2, 16.5, yaw 90). Masaların koltukları `Point_Seat_Extra*` / `Point_Table_Extra*` olarak tesisin kendi işaretlerine eklenir, `RestStopCrowd` oraya da oturtur (probe: 8 yeni koltuk, oturan var).
- **İkram arabası (`ServiceTrolley`, kurulumda her otobüse):** galerinin arkasında koridorda park; E ile itilir (oyuncunun 0,8 m önünde, koridor çizgisinde, ilk sıradan arka sıranın önüne kadar), E ile bırakılır; otobüsten inince ya da itici ayrılınca yerine döner. İterken, eli boş, bir şey istemiş oturan yolcuya E → `RefreshmentStock.ServerTake` + `Passenger.TryServe` (tezgâh stoğundan). Probe: itme/takip/bırakma doğrulandı; yolcuya servis denenmedi (otogarda oturan yolcu yoktu).
- **Trafik (`TrafficManager`):** enum sonuna `Tractor, Ambulance, PoliceCar` (sıra senkron indeksi). `>= BoxTruck` gibi sıra karşılaştırmaları `IsTruck/IsHeavy/IsEmergency` oldu. Traktör sağ şeritte 24-34 km/s, sollanır. Ambulans/polis %60 sirenli (`FlagSiren`): sol şeritte 118-138 km/s, öndekiler sağa geçer (`SirenBehind`), siren sesi (en yakın sirenli araç, 620-1350 Hz wail), ışıklar kırmızı-mavi çift çakar. Otobüsün şeridinde arkasına gelince `TripManager.ServerEmergencyBehind` uyarı, 12 sn takılı kalırsa yolculara -8. Yeni modellerin lambaları `Traffic_HeadLens/TailLight/Amber`, `Siren_Red/Blue`, `Lights_Beacon` (tepe lambası); yeni modellerde L/R adları ters ama sinyaller konumdan ayrılıyor. Yeni modeller `Car_Paint` içermediği için boyanmaz (traktör kırmızı, ambulans/polis beyaz kalır). Probe: sirenler ve tepe lambası yanıp sönüyor, uyarı tetiklendi (otobüs şeritteyken).
- **Kaza yerinde yardım:** kazada sağ emniyet şeridinde ambulans (önde) ve polis (arkada), sirenleri çakar. `BuildStandingCar` liste verilmezse köşe dörtlülerini koymaz.
- **Polis kaputu:** "POLİS" yazısı kaputun 10° eğimine oturtuldu (`Traffic_PoliceCar.glb` POSITION/NORMAL tamponu elle düzenlendi: üst yüz kaput +3 mm, alt yüz -2 cm). Kaynak `.blend`'den yeniden dışa aktarılırsa düzeltme kaybolur.
- **Otoyol gişesi:** ≥30 km ayaklarda `tollAt` (ayağın %30-70'i, ara durak/kazadan 3 km uzak, sondan 4 km önce). 1200 m kala `PlaceToll` düz bir yere (±80 m'de <3°) kurar: bizim 2 şerit (+3, -3) ve karşı 2 şerit (-17, -23), model X'te aynalı (kabin şoför tarafında, solda), "HGS" tabelası, ada collider'ı. Bariyer: otobüs şeridinde 35 m kala ≤33 km/s ise açılır, 85 TL; kapalıyken geçerse kırılır, 1500 TL (+ödenmemişse ücret), yolculara -10. Trafik gişeye yaklaşırken 300 m'de yavaşlar, bariyerler önlerinde açılır (`TrafficManager.CarNear`). Rapora "Otoyol gişesi" satırı (`TripReport.tollCosts`). Probe: açılma+ücret ve kırılma+ceza doğrulandı.
- **Rapor:** "İkram alımı (market)" → "İkram ve alışveriş (market, büfe, çay)".

## Yolcu olayları (2026-10-04, derlendi + play-mode probe; oyunda oynanmadı)

- **Ne:** seferin yol ayaklarında (ToRestStop/ToDestination) ilk olay 80-140 sn sonra, sonrakiler bir önceki bittikten 120-220 sn sonra; aynı anda tek olay. `TripManager.UpdateTroubles` oturan yolculardan birini seçer (en az 2 oturan): fenalaşma %22 (bunun %35'i ağır), sigara %20, telefonda bağırma %20, ağlayan bebek %18, düşen telefon/cüzdan %20.
- **Yolcu tarafı (`Passenger.Trouble`, `trouble` NetworkVariable):** çevredeki (4,5 m) oturanların memnuniyeti saniyede düşer (sigara 0,22, telefon 0,14, bebek 0,16, hasta 0,04; hasta kendisi 0,15). Konuşma balonları 10-16 sn'de bir, ikon Warning, etiket "Fenalaştı - su ya da kolonya götür" gibi ipucu. E ile ilgilenme (`PlayerController.AttendServerRpc` → `Passenger.ServerAttend(eldeki)`):
  - Fenalaşma: su ya da kolonya (harcanır) → +60 TL; boş el → "su ya da kolonya lütfen". 120 sn ilgilenilmezse kötü biter (-30).
  - Ağır: su/kolonya → `AwaitingAmbulance`; otobüs durup dörtlüler 2 sn yanınca 112 aranır, 25 sn sonra ambulans otobüsün arkasına gelir (`ambulancePosition`, sirenler çakar), 8 sn sonra yolcu ambulansa alınır (+150 TL, `tripFollowers`'tan çıkar). Ambulans gelmeden hareket edilirse çağrı iptal. 240 sn'de durulmazsa kötü biter, herkese -8.
  - Sigara: uyar (%40 ilk uyarıda "bitiriyorum" der, 40 sn sonra kendisi söndürür +15; ikinci uyarıda söndürür +30). Telefon: uyar +30. Bebek: su ya da meyve suyu (harcanır) +50. Bunlar 150 sn'de kendiliğinden biter (ilgilenilmedi sayılır).
- **Düşen eşya (`DroppedItem`):** sahibinin koltuğu hizasında koridor zemininde telefon (ekranı yanar) ya da cüzdan. E ile alınır (eller boş olmalı), üstünde sahibinin adı yazar (biletlerdeki isim); yolculara E ile sorulur, yanlış kişi "benim değil" der, sahibi alınca +20 memnuniyet ve 100 TL. 45 sn'de bulunmazsa sahibi "düşürdüm galiba" der; 360 sn'de ya da varışa kadar verilmezse ilgilenilmedi.
- **Rapor:** "Yolcu olayları (N çözüldü): +X TL" (toplama eklenir), "İlgilenilmeyen olay: M". `TripReport.troublesHandled/troublesIgnored/troubleBonus`.
- **Geliştirici menüsü (P):** "Yolcu olayı" (şimdi bir olay), "Gişe (ileride)".
- **Probe:** her olay türü, ambulans akışı, düşen eşya (yanlış/doğru kişi) doğrulandı; 6 olay, 420 TL. Ses (bebek ağlaması) ve duman görseli yalnız kodda kontrol edildi.

## Yolcu olaylarının eşyaları (2026-10-04, batch kurulum + play-mode probe ve ekran görüntüleri)

- **Model:** `Assets/Models/equipments/PassengerEventProps.glb` (`Prop_Baby`, `Prop_Wallet`, `Prop_Stretcher` + `Point_Lie/PushHead/PushFoot`). `PropKit` artık iki model yükler (`passengerProps`, `eventProps`); `PropKit.Has(name)`.
- **Bebek:** ağlayan bebek olayıyla yolcunun kucağına (`Passenger.withBaby`, sefer boyunca kalır; oturur/ayakta konumları elle).
- **Telefonda bağıran:** `Prop_Phone` başın sağında, dik, ekranı yanağa (Head kemiği + yolcunun ekseni; biraz aşağıda kalıyor olabilir).
- **Sigara:** `Hand.R` kemiğinde silindir (mola tesisindeki içicilerle aynı ölçü), duman baş hizasında.
- **Düşen eşya:** `Prop_Phone` / `Prop_Wallet` (yoksa eski kutular).
- **Ambulans:** gelince sedye otobüsün yolcu kapısının yanına (otobüs boyunca), iki sağlıkçı uçlarında (`RestStopCrowd.SpawnPerson`). 4 sn sonra kapı kapalıysa "Kapıyı aç (F)"; açılınca hasta `NpcFollower.BeginLeavingNow(sedye)` ile basamaklardan inip sedyeye yürür, kısa süre sonra kaybolur (+150 TL). Ambulans geldikten sonra otobüs hareket ederse ekip kalır, yeniden çağrı gerekir.
- **Probe:** bebek/telefon/sigara/cüzdan nesneleri yerinde; yolda otobüs, sedye ve sağlıkçılar kapıda, hasta inip sedyeye yürüdü, sonra `Inactive` oldu.

## Düzeltme: uyarı üçgeni gündüz kör edici parlıyordu (2026-10-04, play-mode görüntüyle doğrulandı)

- `TripManager.WarningTriangle` çift taraflı üçgeni aynı 3 köşeyle iki yüz (0,1,2 / 2,1,0) olarak kuruyordu; `RecalculateNormals` ters normalleri ortalayıp sıfırlıyordu. Sıfır normalle güneş ışığı/yansıma hesabı bozuk (aşırı) değer veriyor, bloom bunu dev bir parlamaya çeviriyordu. Artık 6 köşe, her yüz kendi normaliyle (ön -Z, arka +Z); parlaklık (`_Smoothness`) 0,3. Gece farla yansıtma (`ReflectHeadlights`) aynı.

## Arabalar: modeller bağlandı, park yeri, kurulum hatası (2026-10-05, batch kurulum + play-mode probe, ekran görüntüleri ve sürüş testi; oyuncuyla sürülmedi, iki oyuncuyla denenmedi)

- **Arabalar (önceki oturum):** `Car` (`Car.Profiles`): `Car_Hatch` Şimşek GTi (önden, 300 hp), `Car_Coupe` Kartal GT (arkadan, 540 hp), `Car_Rally` Boran RS (4 çeker %40/%60, 620 hp). `Vehicle` araba kipinde (`IsCar`), ayarları `ApplyCarTuning`. Kurulum: **Muavin → Arabaları Kur** (`CarSetup`): `Assets/Prefabs/Cars/<id>.prefab`, ağ listesi `CarNetworkPrefabs.asset`, sahnede `CarParking`. `Set Up Multiplayer Foundation` yeniden çalıştırılırsa bu da yeniden çalıştırılmalı.
- **Modeller geldi:** `Assets/Models/cars/Car_*.glb`, `cars/clusters/Cluster_Car_*.glb` + `Console_Car_*.glb`, `busses/clusters/Cluster_Bus_*.glb` (9 otobüs). Hepsi prompt'taki adlarla birebir; `Resources/ClusterModels.asset` 12 kayıt (`DashModelsSetup`, menü: Muavin → Dash Panel ve Gösterge Modellerini Bağla). Boran RS göstergesinde ibre yok (tam dijital).
- **Hata: prefab'da iki `Vehicle` vardı.** `Car` `[RequireComponent(typeof(Vehicle))]` taşıdığı için `AddComponent<Car>` bir `Vehicle` ekliyordu, `CarSetup` ikincisini ekliyordu. İlki boştu (`bodyModel` Bus_Big, tekersiz) ve göstergeler onu okuyordu: arabaya Bus_Big göstergesi takılıyor, konsol bulunamıyordu (motor START tuşsuz kalıyordu). `CarSetup` artık `GetComponent<Vehicle>()` kullanıyor.
- **Hata: arabalar oyun başında düşüyordu** (sahnedeki (14, 0, -4)'te runtime'da zemin yok). `Car` park edilene kadar sunucuda kinematik tutuluyor; `TripManager.ParkCars` (`BeginBoarding` sonunda, her sefer) sürücüsüz arabaları otogar otoparkının ön sırasındaki boş yerlere koyar: model x 61,05 / 66,05 / 71,05, z 25,5 (+X aynası `Point_TireShop`'tan), burun koridora (+Z). Sadece terminal modeli varsa. `Car.ServerPark` hızı sıfırlar, `NetworkTransform.Teleport`.
- **Probe:** gösterge `Point_Cluster`'a, konsol `Point_Console`'a 0 mm; kokpit görüntüleri doğru. Tam gaz (direksiyonsuz, düz yolda): 0-100 Boran RS ~3 sn, Kartal GT ~4 sn, Şimşek GTi ~5,5 sn; vitesler büyüyor, araçlar dik.
- Probe notu: play-mode probe'da ana menü açık kalır ve `UiFocus.GameInputBlocked` gazı keser; `MainMenu.state` yansımayla `Hidden` yapılmalı.
- **Not:** `Assets/Models/busses/Bus_Minibus.glb` ve `Bus_Panorama.glb` yeniden diskte (git'te izlenmiyor, katalogda yok); kaldırılmışlardı.

## Arabalar: gövde kabuğu, dev menüden getirme (2026-10-05, batch kurulum + play-mode probe ve görüntüler)

- **Gövde yoktu:** glTFast tek kök düğümlü modelde kökü (`Car_Body`) dosyanın köküne katlıyor ve adını dosya adı yapıyor (`Car_Hatch`); gövde mesh'i o kökteydi. `CarSetup` `Car_Body`'yi bulamayıp çocukları taşıdı, kökü (gövdeyle) sildi. Artık kökte mesh varsa ondan ayrı bir `Car_Body` parçası kuruluyor. Gövde kutusu da artık sadece gövdeden ölçülüyor (önce bütün parçalardan).
- **Dev menü (P):** "Şimşek GTi getir", "Kartal GT getir", "Boran RS getir" (`DevCommands.Command.SummonCar*`, enum sonuna eklendi). Sunucu arabayı isteyen oyuncunun 5 m önüne, baktığı yöne dönük koyar (`Car.ServerPark`); biri sürüyorsa, önünde zemin yoksa ya da önü otobüsse reddeder. Binmek için E. Probe: 5,2 m önde, yönü doğru, dik; biniş tamam.
- **Sürücü figürü arabada tavandan çıkıyordu:** `PlayerController.UpdateFigurePose` arabada figürü 0,15 m daha alçaltıyor.
- Probe notu: host'u probe'dan başlatırken `NetworkConfig.ConnectionData = NetworkGameManager.BuildPayload("")` gerekli, yoksa onay reddedilir ve oyuncu doğmaz.

## Zoom tekerleği, araba drifti, dev menü güç adımı (2026-10-05, derlendi + play-mode probe; zoom tekerleği batch'te denenemedi)

- **Zoom (`PlayerController.UpdateZoom`):** sağ tık basılıyken tekerlek yukarı yakınlaştırır, aşağı uzaklaştırır (çentik başına ×0,85; görüşün %20'si ile %95'i arası). Her yeni basış varsayılan %75'ten başlar. Basılıyken tekerlek sadece zoom'un (`PlayerController.ZoomHeld`): bavul çevirme, retarder ve panel düğmeleri onu okumaz.
- **Drift neden yoktu:** (1) klasik lastik modelinde diferansiyel (`SplitThroughDifferential`) her tekere en fazla lastiğin sınırını veriyordu, fazla kuvvet kayboluyordu; teker hiç "patinaj" sayılmadığı için ASR kapalı olsa da arka tutunmasını kaybetmiyordu (ASR da hiç devreye girmiyordu); (2) el freni dört tekere birden ve kilitlenmeden; (3) kayan lastik tam tutunuyordu.
- **Düzeltme (sadece arabalar):**
  - `driveAsked`: motorun her tekere istediği kuvvet (diferansiyelden önce). Sınırı aşarsa patinaj: ASR açıkken gaz kesilir (lamba), kapalıyken yanal tutunma aşım oranına göre %85'ten %30'a düşer (`TractionAndStability`).
  - Space basılı = el freni (`carHandbrakeHeld`): sadece arka tekerlere (`handbrakeForce`), ABS'siz; hareket halindeyken kilitli arka teker yanal tutunmanın %30'unu tutar. Çekiliyken ESP devreye girmez. Konsoldaki el freni (dörtlü park freni) ayrı.
  - `VehicleWheel.SlideGripShare` (araba 0,72, otobüs 1): kayma açısı 8°'den 20°'ye çıkarken yanal tutunma bu orana iner.
  - Arabaya binince ipucu: drift için Space, gazla kaydırmak için konsoldan ASR/ESP kapat. ASR/ESP varsayılan açık.
- **Probe (otogar avlusu):** Kartal GT ASR/ESP kapalı, 47 km/h tam gaz + tam direksiyon: 45° kayma ve dönüş; düşük hızda 14° kaymayla sürekli daire. Boran RS 69 km/h'de 23–60°. GTi (önden, açık) 5–16° önden kayma. El freni 72 km/h'de 33°. Yoldan çıkan araba dünyanın altına düşüyor (yolun dışında zemin collider'ı yok; arabalar için açık sorun).
- **Dev menü güç:** "-100 hp / -100 Nm", "+100 hp / +100 Nm" (`Vehicle.ServerDevAddPower`, `netExtraHp` / `netExtraTorque`; eski `netPowerScale` kalktı). Hp tork eğrisini (taban hp + ek) / taban hp ile ölçekler, tork her devirde gaza göre sabit eklenir. İsteyen kişinin sürdüğü araca (araba da), yoksa otobüse uygulanır. Etiketler `SettingsMenu.RelabelPowerButtons` ve `PlayerSceneSetup`'ta.

## Performans: 17 ms → 7 ms, 120 fps hedefi (2026-10-05, editör/batch profil + kullanıcının build ve development build raporları)

- **Ölçüm aracı:** `PerfCapture` (runtime) - P menüsü "Performans ölçümü başlat / bitir", editörde Muavin > Performans Ölçümü Başlat / Bitir. Menü açıkken geçen kareler sayılmaz. Rapor: editörde proje klasöründe, build'de `%USERPROFILE%\AppData\LocalLow\DefaultCompany\Muavin Sim\PerfReport.txt`. İçerik: kare süresi dağılımı (%95/%99, takılmalar), CPU (ana thread işi / bekleme / render thread) ve GPU, darboğaz payı, ana thread dağılımı, script ve kamera tek tek, render sayaçları, bellek/GC, sıçrayan işaretler. Script isimleri sadece editörde ve Profiler açıkken gelir (build vermez). `PerfCaptureMenu` Frame Timing Stats'ı açık tutar (build'de GPU süresi için).
- **Yapılanlar:**
  - `LightProbesOff`: bake edilmiş prob yok, ama hareket eden her renderer için prob enterpolasyonu yapılıyordu (ana thread ~4,6 ms + job'larda ~12 ms). Bütün renderer'larda `lightProbeUsage = Off` (görüntü aynı, ortam ışığı). Sahne başta, her dünya kaymasında ve 20 sn'de bir **kare başına 2000 obje** dilimlerle taranıyor (tek karede tarama 27 ms takılma yapıyordu); trafik ve kalabalık oluşturulurken `Apply`. Aynı taramada 30 cm'den küçük, görünür renderer'ların gölgesi kapanıyor (skinned ve parçacık hariç).
  - Aynalar (`BusMirrors`): sırayla, toplam saniyede 60 çizim (ayna başına 30 Hz), uzak düzlem 600 → 300 m.
  - `Vehicle.CameraNear` (kamera 14 m içinde): `InstrumentCluster.LateUpdate` ve `DashPanel.Update` görsel kısmı sadece o zaman (park halindeki arabalarınki boşuna çalışıyordu). Yolcu çağrı sesi sayımı her zaman.
  - `RouteCulling`: rota renderer'ları boyutlarının 100 katından uzakta çizilmez (`KeepPerMeter`; hücre içinde boyuta göre sıralı, sadece sınırı geçenler değişir).
  - `TripManager.TickDismantle`: görüş dışına çıkan otogar/durak tek karede değil, karede 150 obje silinir (büyük otogar ~25 ms takılma yapıyordu).
  - URP: opaque texture kapalı (kullanan yok), yumuşak gölge yüksek → orta, gölge kademeleri 4 → 2 (bölme 0,3); SSAO derinlikten normal, yarım çözünürlük, opak sonrası (ön geçiş yok).
- **Sonuç (kullanıcının build'i, 7800X3D + 4070 Ti Super, 1080p, gece):** CPU 7,55 ms, GPU 3,32 ms, 132 fps (önce editörde 17–19 / 10,5 ms). Development build (gündüz): CPU 7,06, GPU 3,78, %95 8,8 ms. Darboğaz %100 CPU. Bu bölümün son değişiklikleri (dilimli tarama, aynalar 60/sn, CameraNear, boyut gizleme, dismantle, 2 kademe) henüz build'de ölçülmedi.
- **Kalan takılmalar:** ilk kez çizilen shader'lar (110–215 ms; P menüsündeki shader kaydı yenilenmeli), dünya kayması anı.
- **Düzeltme:** `PlayerController.OnPlaceBaggage` host'ta bölme bilgisi istek içinde temizlendiği için NullReference atıyordu (development build konsolunu da şişiriyordu).

## Grafik kalitesi: Düşük / Orta / Yüksek (2026-10-05, derlendi + batch play-mode probe ve ekran görüntüleri; zayıf bir makinede denenmedi)

- `GraphicsQuality` (ESC → Ayarlar → "Grafik kalitesi", sırayla değişir; `PlayerPrefs` `Settings.GraphicsQuality`, `SaveVault` listesinde). İlk açılışta VRAM'e göre: ≥ ~7,5 GB Yüksek, ≥ ~3,5 GB Orta, altı Düşük.
- Seviyeler (Düşük / Orta / Yüksek): render ölçeği 0,75 + FSR / 1 / 1; gölge 30 m 1 kademe 1024 sert / 40 m 2 kademe 2048 yumuşak / 50 m 2 kademe 2048 yumuşak; ek ışık (far, sokak lambası) gölgesi yalnız Yüksek; SSAO yalnız Yüksek; aynalar 192 px 20/sn / 288 px 40/sn / 384 px 60/sn (`BusMirrors.MakeTextures`, ayar değişince yeniden); `RouteCulling` boyut çarpanı 60 / 80 / 100 ve en uzak görüş 900 / 1200 / 1600 m; sis en fazla görüşün %80'i (`WorldEnvironment`); kalabalık %40 / %70 / %100 (`RestStopCrowd` oturan/sigara/kuyruk, esnaf müşterisi).
- URP asset'i yerinde değiştirilir; editörde play bitince (`Application.quitting`) eski değerlere döner (probe: md5 aynı). Yumuşak gölge ve ek ışık gölgesi internal setter'lı, alan adıyla (`m_SoftShadowsSupported`, `m_AdditionalLightShadowsSupported`).
- Probe: seviyeler doğru uygulanıyor; Düşük'te görüş 900, sis 720, uzak düzlem 900; görüntüde kenar görünmüyor.
- Sıradaki (zayıf CPU için): insan figürü parçalarını tek skinned mesh'te birleştirme, uzak NPC/trafik güncellemelerini seyreltme.

## Işıklar, acil araç sıklığı, GPU occlusion culling (2026-10-05, derlendi + batch play-mode görüntüleri)

- **Bake edilecek ışık yok:** güneş/ay gün-gece döngüsüyle dönüyor; diğer bütün gerçek ışıklar (far, fren/geri, kabin, gösterge) hareketli araçlarda; sokak lambaları havuzla kameranın yakınına taşınıyor ve gece yanıyor. Dünya da runtime'da kuruluyor ve kayıyor, lightmap bake edilemez. Sokak lambaları zaten "cam parlar, gerçek ışık sadece en yakın N'de" yöntemiyle.
- `StreetLights`: gerçek ışıklı lamba sayısı `GraphicsQuality.StreetLights` (Düşük 8 / Orta 16 / Yüksek 24).
- Trafik: `TrafficManager.SpawnWeights` ambulans 1,5 → 0,4, polis 2 → 0,5 (toplamın ~%2,8'inden ~%0,7'sine). Kaza yerindeki ambulans/polis ve yolcu olayındaki ambulans değişmedi.
- URP: `m_GPUResidentDrawerEnableOcclusionCullingInCameras` açık (GPU Resident Drawer ile, dinamik dünyada çalışır; önü kapanan objeleri GPU'da atlar). Görüntüde eksik/titreyen bir şey görülmedi (3 açı).

## CPU ve RAM: rotalar ayrı yüklenir, prop instancing, koltuk birleştirme, uzak figür/trafik seyreltme (2026-10-05, batch kurulum + play-mode probe ve karşılaştırmalı görüntüler; build'de ölçülmedi)

- **Sadece aktif rota bellekte (`RouteSet`):** rota kökleri `Assets/Resources/Routes/Route_*.prefab`; `RouteSet.Entry.resource` ("Routes/Route_...") ile `Load` (Instantiate, adı prefab adı, `-WorldOrigin.Offset`'te) ve `Unload` (Destroy + bir kare sonra `Resources.UnloadUnusedAssets`). Sahnede rota kökü yok (sahne 10 → 7,8 MB). Dönüştürme: `RouteResources.Convert` (sahne kurulumu `SetupRoutes` sonunda; menü Muavin > Rotaları Ayrı Yüklenir Yap). Rota dışından rota içine referans yok (probe).
  - **Düzeltme:** `RouteSurfaces` malzemeleri sadece başta tarıyordu; sonradan yüklenen rota (hat değişince) ham glb malzemesiyle kalırdı. Artık `RouteSet.Load` → `RouteSurfaces.Apply(root)`.
- **Rota prop instancing (`RoutePropInstancer`, runtime):** Delineator, TreeRound/Pine/Poplar, Bush, Rock, KmStone renderer'ları kapatılır, her biri (köke göre matris, boyut) 160 m hücrelerde tutulur; 0,2 sn'de bir RouteCulling.Range ve `GraphicsQuality.KeepPerMeter` kuralıyla görünenler mesh/malzeme başına toplanır, her kare `Graphics.RenderMeshInstanced` (1023'lük parçalar, gölgeli, prob kapalı, `camera` boş = aynalar dahil). Kırıkkale: 16.349 renderer → 12 grup. Görünürlük `Camera.main`'e göre (test kamerası başka yerdeyse çizilmezler). Sokak lambaları (gece cam malzemesi değişiyor) ve binalar renderer kaldı. Karşılaştırmalı görüntü birebir aynı.
  - Kalan büyük grup: `RouteBuildings`'in runtime kurduğu binalar (~19 bin renderer, MaterialPropertyBlock renkli) - ileride per-instance renkle instancing adayı.
- **Koltuk birleştirme (`BusSeatMerge`, editör):** SeatMesh_Single/Double/RearBench, SeatCover_, Seat_Armrest, Seat_Net renderer'ları malzeme başına alt-mesh olarak tek `SeatsMerged` renderer'a (mesh `Assets/Models/busses/Generated/<id>_SeatsMerged.asset`); orijinal objeler renderer'sız kalır. Otobüs başına 74-179 → 1. Sahne kurulumunda her prefab'a (`BuildBusPrefabs`) ve sahne otobüsüne; menü Muavin > Otobüs Koltuklarını Birleştir. Şoför ve muavin koltuğu dışarıda. `BusLook`/`BusModsVisual` malzeme adıyla property block verdiği için birleşik renderer'ı da boyar.
- **Uzak figürler:** `HumanAnimator` grafiği `DirectorUpdateMode.Manual`; 20 m içinde her kare, 20-60 m iki karede bir, 60 m+ veya ekran dışında dört karede bir `graph.Evaluate(biriken süre)` (figür başına rastgele faz). `PassengerLife` kafa dönüşünü sadece `PosedThisFrame` karelerinde ekler (yoksa birikirdi). `NpcFollower.MoveAndFace`: yerde ve hareketsizken `CharacterController.Move` 10 adımda bir.
- **Trafik görseli (`TrafficManager.Show`):** 250 m ötesi araçlar üç fizik adımında bir (biriken süreyle) taşınır; gövde eğimi ve teker dönüşü sadece 120 m içinde. `Simulate` (sunucu davranışı) değişmedi.
- **Dokular:** 17 ayrı dokuda streaming mipmaps + kalite ayarında açık (glb içindekiler kapsanmıyor, kazanç küçük). Düşük kalitede `QualitySettings.globalTextureMipmapLimit = 1` (bütün dokular yarım çözünürlük, VRAM ~1/4).
- **Silindi:** referanssız `Assets/Models/environment/AnkaraKirikkale_Road.glb` (26 MB; build'e zaten girmiyordu).

## Development build raporu sonrası düzeltmeler (2026-10-05, derlendi + play-mode görüntü)

- **Rapor (19:18, Eskişehir'de bitti):** ana thread 6,82 ms, GPU 2,34 ms, 145 fps; render 2,21 → 1,27, aynalar 0,94 → 0,25, culling 1,10 → 0,54, SetPass 672 → 237. Renderer sayısı 115 bin: sızıntı değil, Eskişehir'de 10.725 bina var (Kırıkkale 2.041). Kötüleşen: Script Update 0,79 → 1,54, %95/%99 8,8/9,8 → 9,6/11,6; parçacıklar 0,83 (yağmur, çarpışma 0,64).
- `RoutePropInstancer`: görünürlük seçimi her 0,2 sn'de bütün görünür objelerin matrisini yeniden hesaplıyordu (Eskişehir'de 26 bin) → sıçramalar. Artık hücre başına mesh/malzeme "run"ları (büyükten küçüğe, dünya matrisleri hazır; sadece rota yüklenince/kayınca `Place`), seçim = her run'ın başından blok kopyası (`Array.Copy`), kamera 5 m gitmedikçe ve mesafeler değişmedikçe yeniden seçim yok.
- `HumanAnimator` değerlendirmesi artık Update'te olduğu için ~0,2 ms "Animator"dan "Script Update"e taşındı (gerçek artış değil).
- Yağmur/kar: `collision.enableDynamicColliders = false` (sabit objeler damlayı durdurmaya devam eder; otobüs içi `KeepOutOfBuses` ile temiz). Yağış yoğunluğu `GraphicsQuality.ParticleShare` (0,35 / 0,65 / 1).
- Kalan takılmalar: rota değişimi (Update 111 ms, GRD kaydı 26 ms, Resources yükleme) - rapor ekranında, hat başka rotaya geçerken; ilk çalan ses klibinin yüklenmesi (`SoundManager.LoadFMODSound` 33 ms); font atlası (`Font.CacheFontForText` 11 ms).

## Yükleme ekranı: rota değişimi ve otobüs değişimi (2026-10-05, derlendi + play-mode probe ve görüntü)

- `LoadingScreen` (runtime, DontDestroyOnLoad, overlay canvas sortingOrder 100): ana menünün yükleme ekranının görünümü (başlık, durum yazısı, kayan şerit, `MainMenu.Tips`'ten ipucu - artık `internal`). `Show(yazı)`, `HideAfter(sn)`: gerçek saatle (`realtimeSinceStartup`, yükleme karesi saniyeler sürebilir) ve en az 10 kare sonra kapanır; en fazla 15 sn açık kalır.
- Açıkken `UiFocus.MenuOpen` doğru: oyun girdisi kapalı, `PerfCapture` bu kareleri saymaz (yüklemenin uzun karesi ve sonraki takılmalar rapora girmez).
- Rota: `RouteSet.NeedsLoad(i)`, `ActivateWithScreen(i)` (ekran açılır, yükleme bir kare sonra; istemciler `routeIndex` değişince bunu kullanır), `Activate` sonunda `HideAfter(0.6)`. Sunucu: `TripManager.StartTrip` yeni hat yüklenmesi gereken rotadaysa ekranı açıp seferi bir kare erteler (`StartTripNextFrame`, `routeLoadHeld`); sefer öncesi otobüs değişiminde (`SwapBus`) "Otobüs hazırlanıyor..." ekranı. Ekran rota yüklemesinden bir kare önce açılıyor (probe: göster 3213. kare, yükle 3214.) ve 5 sn'lik yükleme karesi ile sonraki 600/276 ms'lik takılmaların üstünde kalıyor.
- `PlaceBusOwnerRpc` ve `RoadGenerator`'daki `Activate` çağrıları senkron kaldı (o noktada rota genelde yüklenmiş olur).

## "Diğer güzergâh" sonrası eski otogarın dikili kalması (2026-10-05, koddan; play-mode'da doğrulanmadı)

- **Belirti:** dev menüden "Diğer güzergâh" (`ServerDevOtherRoute`) basınca otogar "garip" doğuyordu: iki rota da rota uzayında (0,0,0)'dan başlıyor ama Kırıkkale (−0,47, 0,88) yönüne, Eskişehir −Z yönüne gidiyor. Otogar kökü = `Point_BusDoor`; iki otogarın merkezi ~86 m ayrı ve ~154° dönük düşüyor. `RebuildStopVisual` yalnız 80 m içindeki "emekli" yapıları siliyordu; eski otogar (lastikçi, satıcılar, aksesuarlar dahil) `RouteCulling.Range + 50` m uzaklaşılana kadar yeni rotanın yolunun ve otogarının üstünde çapraz dikili kalıyordu (eski rota yüklü olmadığından altında yol da yoktu).
- **Düzeltme (`TripManager`):** `RouteSet.Changed` → `OnRouteChanged`: emekli yapıların hepsi hemen sökülür (`Dismantle`: önce `SetActive(false)` - collider'ları aynı kare gider, sonra `dismantling` ile parça parça yok edilir). Duran durak başka bir `RouteSet.Version`'da kurulduysa (`stopRouteVersion`) `RebuildStopVisual` onu emekli etmek yerine söker; istemcide rota yüklenmeden önce gelmiş durak (`!IsServer`) yeni rotanın üstünde yeniden kurulur (lastikçi/pompa raycast'leri ve `ClearBuildingsUnder` yeni rotaya göre). Sunucuda `StartTrip` zaten `stopKind = None` ile indiriyor.
- Not: `BuildTireShop` `Ground()`'u `placingStop` olmadan çağırıyor; yakındaki emekli bir platforma denk gelebilir (rota değişiminde artık emekli kalmadığı için konu dışı).

## Yağmur/karda gökyüzünün ortasında "açık" yama (2026-10-05, koddan; play-mode'da doğrulanmadı)

- **Belirti:** yağmurlu veya karlı havada yukarı bakınca bakılan yer açık gökyüzü gibi görünüyordu, bulutlar orada yokmuş gibi.
- **Sebep:** kapalı hava kubbesi (`OvercastDome`, kameraya bağlı 900 m yarıçaplı sis rengi küre) sabitti; `RouteCulling` ise kameranın uzak düzlemini `sisBitişi × 1,25 + 60` yapıyor (yağmurda 520 → 710 m, Düşük kalitede en çok 900 m, sabah sisinde 260 m). Uzak düzlem kırpması görüş yönündeki derinliğe göre olduğu için kubbe ekranın ortasında (derinlik 900 > 710) kırpılıp kenarlarda (900·cosθ < 710) çiziliyordu: bakılan yerde prosedürel gökyüzü, çevresinde gri kubbe.
- **Düzeltme (`WorldEnvironment.UpdateClouds`):** kubbe çapı her kare `min(900, uzakDüzlem × 0,9) × 2` (1 m'den az değişimde dokunulmuyor). Bulutlar 380-500 m irtifada; yağmurda kubbe 639 m'ye iner, tepedekiler yine içinde kalır, ötesindekiler zaten siste.

## Takograf tavan konsoluna taşındı, muavin çağrı ekranı eklendi (2026-10-05, koddan derlendi; sahne kurulumu ve play-mode doğrulaması yapılmadı)

- **Takograf (`PlayerSceneSetup.SetupTachograph`):** panelden kaldırıldı; şoförün tam üstünde tavanın ön kenarında "OverheadConsole" kuruluyor (ön camın üst kenarının 0,28 m arkasında, tavanın altında). Model `Assets/Models/equipments/OverheadConsole.glb` varsa o (kök = üst yüz ortası, `Point_Tachograph` ünitenin merkezi ve duruşu), yoksa koyu kutu (0,46 × 0,16 × 0,34). Ünite (`Tachograph.glb`, artık merkezi pivotta) kutunun arka-alt kenarına yarı gömülü, ekranı `Point_DriverEye`'a 25-45° aşağı dönük (`TurnedDownAt`). Eski panel noktası `DashConsole` adlı boş obje olarak duruyor; radyo (`RadioUnit`) artık oraya kuruluyor (eskiden takografın 0,26 m önüne).
- **Ön tavan ölçümü (`FrontCeilingLocal`):** `Bus_Glass_Windshield` köşelerinden cam üst kenarının x'i (orta 1 m şeritte en yüksek köşeler), `Int_Ceiling*` köşelerinden o x'in 0,3 m gerisinde verilen z'deki tavan alt yüzü (0,3 m pencerede en düşük köşe). Parça yoksa göz noktasından tahmin (x−0,6 / y+0,75). Mesh köşeleri editörde okunuyor.
- **Muavin çağrı ekranı (`ServiceCallDisplay`, yeni; `SetupServiceCallDisplay`):** tavan konsolunun hemen sağında (z = göz + 0,57), tavanın altında, yolculara (+X) dönük ve 12° aşağı eğik panel. Model `ServiceDisplay.glb` varsa o (kök üst yüz ortası, ekran +Z, `Point_Display` cam merkezi; pivot altında 180° çevrilir), yoksa 0,62 × 0,28 × 0,05 panel + 0,56 × 0,22 siyah cam. Dört satır: koltuk no (sağa yaslı, x −0,17), ok (mesh: çubuk + üçgen, Rubik'te "→" yok), istek (sola yaslı, x −0,10); 4 cm harf, 5,2 cm satır aralığı. Satırları her peer kendi `Passenger.All`'dan doldurur: `InTrip && IsSeated && WantedDrink != None`, en az sabrı kalan (en eski istek) üstte; 4'ten fazlaysa 4 sn'de bir sayfa döner; servisteki otobüs değilse karanlık. Yazı malzemesi çalışma anında `UiTheme.Text3DMaterial`, ok `RuntimeMaterials.Unlit` kopyası (turuncu LED rengi, hedef tabelayla aynı).
- Otobüs prefabları yeniden üretilmeli: `Tools > Set Up Multiplayer Foundation`.
- Model promptları: `muavin-sim-assets/PROMPTS_2026-10-05_muavin_ekrani_tavan_konsolu.md` (çağrı ekranı, tavan konsolu).
- **Modeller geldi (2026-10-05 22:42):** `muavin-sim-assets/Equipments/ServiceDisplay.glb` ve `OverheadConsole.glb` → `Assets/Models/equipments/` altına kopyalandı. Doğrulandı (glb JSON): ikisinde de kök üst yüzün ortası; ekran/çağrı yüzü +Z (Tachograph.glb ile aynı). ServiceDisplay 0,62 × 0,28 × 0,05, cam 0,56 × 0,22 (z = 0,016, merkez y −0,14), `Point_Display` (0, −0,14, 0,019), malzemeler Display_Body/Glass/Led. OverheadConsole 0,46 × 0,16 × 0,34, `Point_Tachograph` (0, −0,072, 0,079), +Z'si (0, −0,82, 0,57) yani 55° aşağı-şoföre, +Y'si eğik yüz boyunca yukarı-şoföre; malzemeler Console_Body/Switch/Lens. Kurulum kodu değişmeden uyuyor; prefablar henüz yeniden üretilmedi.

## Gösterge modelleri v2 (2026-10-05 23:16; glb JSON ile doğrulandı, oyunda bakılmadı)

- Dokuz `Cluster_Bus_*.glb` yeniden üretildi (`muavin-sim-assets/busses/clusters/`, Blender `_cluster_build/cl_build2.py`), `Assets/Models/busses/clusters/` üstüne kopyalandı; eski sürümler `%LOCALAPPDATA%\Temp\claude\old_clusters\`'da. Kontrol: her birinde `Cluster_<Body>` gövde, `InstrumentCluster.Styles` ile birebir aynı `Needle_*` seti (eksik/fazla yok), beklenen `Screen_*` quad'ları, 10-23 `Lamp_*` (Cluster_Lamp_* malzeme + Cluster_Icons dekal), boyutlar eskiyle aynı (0,52-0,82 m), yüz +Z (ibre z merkezi gövdeninkinden önde), ibre dönüşü kimlik. 9-24 bin üçgen, 1-5 MB. Kod değişmedi; `ClusterModels.asset` aynı dosyalara bağlı, sahne kurulumu gerekmez.

## Eskişehir rotasında zemin/çimen taşması tespiti (2026-10-05, model verisinden; oyunda bakılmadı)

- Araç: `muavin-sim-assets/_roadgen_libs/road_overlap_check.py` (`python road_overlap_check.py P1` ...). Bölüm glb'lerini okuyup oyunun `SinkUnderRoad` (yol altındaki Ground/Ground_Fill köşeleri yolun 6 cm altına, yolu delen üçgenler 3 m'ye kadar bölünür) ve `SinkFarTerrain` (Terrain_Far yakın zeminin 2 m altına, tamamen örtülü üçgenler atılır) adımlarını birebir taklit eder, komşu bölümlerin ağlarını da katar; sonra yol koridorunu (orta çizgiden −34..+14 m, 8 m'de bir) örnekleyip zeminin yol yüzeyinin üstünde kaldığı yerleri km olarak listeler. Orta çizgi katlanması (şeritlerin olması gereken yanaldan 4 m+ uzakta bulunması) ve dar kurplar da ayrıca ölçüldü.
- Sonuç: P2, P3, P4A, P4B temiz (zemin her örnekte yolun 3-10 cm altında; P2 km 18,47'de tek örnek +0,5 m). Bütün sorunlar P1 (Ankara-Sincan):
  - km 6,99-7,45: rota Sakıp Sabancı Bulvarı kavşağında 213°'lik lup rampasına giriyor (yarıçap 20-26 m) ve km 7,00-7,03 / 7,29-7,32'de kendi üstünden geçiyor (köprü km 7,007). Alttaki yolda karşı yönün iç banketi bizim şeridin 0,9 m üstünde; zemin alttaki yola göre değil üstteki yüzeye göre batırıldığı için km 7,22-7,38'de (168 m) bütün koridorda yolun 0,7-2,2 m üstünde kalıyor. "Yolu kapatan" yapı bu.
  - km 0,83-0,89 (56 m): sağ yarma (yamaç +2,2 m); zemin sağ bankette +1,0 m, refüjde +0,5 m.
  - km 6,69-6,96 (272 m): sol yarma (yamaç +2,1 m); zemin sol dış bankette +1,0, karşı şeritte +0,8, refüjde +0,7 m. Mekanizma: oyun yalnızca yolun altındaki köşeleri batırıyor; yarma kenarını kesen üçgenler (yüksek dış köşe → batırılmış iç köşe) bölünmüyorsa kenar boyunca 1-2 m'lik toprak kaması kalıyor.
  - km 0,58-0,74: AŞTİ çıkışında 19 m yarıçaplı sağ kurplar; katlanma yok, sadece dar.
- Uzak arazi (Terrain_Far) suçsuz: örtülü üçgenler atıldığı için yola ulaşmıyor. `RoadsideGrass` yalnız Ground*/Road_Median collider'ına çimen koyduğu için yola çimen koymuyor; yarma kamalarının üstüne koyabilir.
- Model tarafı düzeltme promptu kullanıcıya yazıldı (rota üreticisi `_roadgen_libs/ae_*.py`: lupu ana yoldan geçir, koridoru zemine kes). Oyun tarafı seçenek: `SinkUnderRoad`'da yol kenarını kesen üçgenleri (bir köşesi yol üstünde, biri değil) 1,5 m'ye kadar bölmek kamaları kaldırır; yapılmadı.

## Eskişehir rota modelleri v3: lup kaldırıldı, koridor zemine kesildi (2026-10-06; model verisiyle doğrulandı, sahne kurulumu yapılmadı)

- `muavin-sim-assets/environment/AnkaraEskisehir/*_Road.glb/json` (23:56-23:58) → `Assets/Models/environment/AnkaraEskisehir/` üstüne kopyalandı; eskiler `%LOCALAPPDATA%\Temp\claude\old_eskisehir_route\` (üretici de `_prev_before_loopfix_2026-10-05` klasöründe saklıyor).
- Değişen: P1 13.942 → 13.643 km (km 7'deki 299 m'lik kavşak lupu gitti; kendine 40 m yaklaşan nokta yok). P2-P4B uzunlukları aynı, `global_km_start` 0,299 km azaldı (ekler 71,851 / 132,363 / 178,867; toplam 225,37 km). Bütün bölümlerde yol koridoru Ground/Ground_Fill'den kesilmiş (yol altında yakın zemin yok; oyunun `SinkUnderRoad`'u artık 0 köşe batırır), kenarda zemin boşluğu yok, basamak yalnız P2 km 18,15-18,18 (+3,9 m) ve 22,91-22,92 (+3,6 m, sol dış kenar, 10-30 m) ve P2 km 18,17'de +0,5 m tek örnek - önemsiz, bir sonraki model turunda düzeltilir. AŞTİ çıkışındaki 19 m'lik kurplar (km 0,58-0,74) olduğu gibi (gerçek rampa; katlanma yok).
- Kod: `TripManager.lines` Eskişehir hatları 300 m kısaltıldı (Sincan 13,5 km; Polatlı 71,6 / mola 37,7; Sivrihisar 132,1 / mola 72,2; Eskişehir 224,7 / mola 111,7) - yerler fiziksel olarak aynı, yalnız km kaydı. `PlayerSceneSetup` Eskişehir `townUntil` 13.500.
- Kontrol aracı: `_roadgen_libs/road_overlap_check.py`; `ROUTE_DIR` ortam değişkeniyle başka klasör; **`python -P`** ile çalıştır (klasördeki Blender numpy kopyası sistem numpy'ını gölgeliyor). Yeni kontroller: yol kenarında zemin boşluğu / basamak.
- Yapılacak: `Tools > Set Up Multiplayer Foundation` (rota prefabı, `Assets/Routes/AnkaraEskisehir.asset`, Generated mesh'ler, binalar yeniden üretilir), sonra Eskişehir hattında km 0,8 / 6,7-7,5 / 18,2 görsel kontrol.

## İkram arabası: üstü tepsi oldu, ikramlar üstünde taşınıyor (2026-10-06; derlendi, play-mode'da denenmedi)

- `ServiceTrolley` yeniden yazıldı (çalışma anında kurulur, prefab yeniden üretimi gerekmez):
  - Modelin üstündeki hazır bardak/şişe/cam vitrin (`Food_*`, `Vendor_*` malzemeli alt mesh'ler) `StripProps` ile Awake'te atılıyor: mesh'in o alt mesh'leri olmayan bir kopyası; mesh okunamazsa o malzemeler saydam yapılıyor.
  - Tepsi: `Point_Tray` (yoksa y 0,93) üstünde 6 yer (2 × 3, ±0,09 / 0,17 m aralık). `NetworkList<ushort> tray` (tür << 8 | doluluk %). Görseller `DrinkVisual.Create` ile her peer'da listeye göre yenilenir.
  - E: elde ikram varsa arabaya koy (`PlaceServerRpc(doluluk)` → `PlayerController.ServerTakeFromHand`); eli boşken tepsideki bir ikrama nişan (kamera ışınına 11 cm, `AimedSlot`) → arabadan al (`TakeServerRpc` → `PlayerController.ServerGiveDrink(tür, doluluk)`, doluluk sahibine `SetDrinkFillOwnerRpc` ile gider; NV'den önce gelirse `pendingFill`); nişan yoksa it / bırak. Kök collider 1,24 m'ye yükseltildi ki tepsideki ikrama nişan alınabilsin.
  - `ServerServe`: isteyen yolcuya tepsiden istediği (yoksa tost "arabada yok - tezgâhtan alıp koy"); istek yoksa bileti görülmüş yolcuya tepsideki ilk ikram teklif (`TryServe` → `TryOffer`); reddedilen tepside kalır. Stoktan sihirli servis kaldırıldı.
  - `Interactable.Prompt` artık `virtual`; arabanın nişan yazısı duruma göre (koy / al / it / bırak / dolu / elin dolu).
- `PlayerController`: arabayla E yolcu kapsamı genişledi (istek yoksa ve tepsi doluysa, bileti kontrol edilmişse teklif); yolcu nişan yazısı tepsiyi gösterir. `ControlsHelp` E satırı güncellendi.

## Kokpit: kontak anahtarı, direksiyon kolları, ek panel, mikrofon, güneşlik, Alt bakış (2026-10-06; derlendi, play-mode'da denenmedi)

- **Modeller** (`muavin-sim-assets/busses/dashboard/` → `Assets/Models/busses/dashboard/`): `DashPanel_Drive_Old.glb` (Key_EngineStart + Bezel/Lamp, Knob_Lights, Button_PassengerCall, Button_DriveSpare1), `CruiseStalk.glb` (Stalk_Cruise, Button_CruiseSet uçta, Button_CruiseUp/Down üst-alt kanatlar, Lamp_CruiseSet, Point_Pivot; kol +X boyunca 0,13 m), `IndicatorStalk.glb` (Button_SignalUp/Down, Button_Flash +Z yüzde, Knob_Wipers bilezik x 0,109, Button_Washer uçta), `PaHandset.glb` (Bezel_Announce kızak, Button_Announce ahize, Lamp_Announce), `SunVisor.glb` (Lever_SunVisor menteşe X, −Z boyunca katlı), `DashPanel_Extra.glb` (Rocker_Limiter/Kneel/AirHorn/ReadingLights). `DashModels` yeni alanlar, `DashModelsSetup.Assign` dosya adlarıyla bağlar (script yeniden yüklenince kendiliğinden).
- **DashPanel:** yeni `Control`'ler ve `Kind.Key`. Eski gövdelerde (`Bus_MidiOld/CoachOld/Retro80`) sürüş pod'u `DashPanel_Drive_Old`: anahtar tık → kontak (60°, yerel `keyOn`), tık → marş (90°'ye gidip döner, `DriverToggleEngine`), motor çalışırken tık → kapat. Ek panel sağ konsolun üstüne (`RendererBounds` ile). Kollar `Vehicle.SteeringWheelTransform` kolonunda (kolon = tekerleğin yerel up'ı, göze göre işaret): sağ kol +X = otobüs sağı (`LookRotation(-right, up)`), sol kol +X = sol, +Z şoföre. Mikrofon `DashConsole` anchor'unda. Güneşlik göz +0,5 ön / +0,62 yukarı, menteşe yanal; açılınca X'te −105°. `Spec.Bare` (yazı yok, kendi yarıçapı), `Switch.PressAxis/PressDepth/KnobAxis` (kanatlar ±Y, uçlar −X, selektör −Z, ahize +Y 3 cm, silecek bileziği X'te 0-90°).
- **Vehicle:** `CabinSettings` bit 21-24: Limiter / Kneel / ReadingLights / Visor. `LimiterKmh` 100 → `TopSpeed`. `DriverToggleCruise`, `DriverAdjustCruise(±5 km/s; kapalıysa o hızı tutar)`, `DriverSetSignal`, `DriverFlash` (0,5 s), `DriverAirHorn` (1,1 s; `hornUntil/flashUntil` K/Y ile birleşir). Alçaltma: `VehicleWheel.Kneel` yayı kısaltır (`springStrength * max(0, compression − Kneel)`); `Vehicle` duran otobüste 6 cm'e 4 cm/sn ile iner, hareketle kalkar.
- **Diğer:** `WorldEnvironment.SetSunVisor(by, down)` → bloom/flare "golden" ×0,15 (sürülen otobüsün paneli yazar). `BusExteriorLights`: okuma lambaları kabin ışığını en az 0,35'te tutar. `PlayerController`: Alt ile bakış denendi ve kullanıcı isteğiyle geri alındı; kokpit bakışı eskisi gibi (fare her zaman bakar). `ControlsHelp` güncellendi.
- Prefab yeniden üretimi gerekmez (panel/kollar çalışma anında kurulur). Unity'de DashModels.asset'in yeni alanlarının dolduğunu konsolda `[DashModels] Panel modelleri bağlandı` ile kontrol et.
- **Hata (2026-10-06):** 01:14'teki kurulumda tavan konsolu, takograf ve yolcu istek ekranı otobüsün ARKASINA kurulmuştu (Bus_Big'de x +6,9; göz −5,5). `FrontCeilingLocal` ön cam üst kenarını `Bus_Glass_Windshield` köşelerinin en yükseklerinden alıyordu; o mesh arka camı da içeriyor ve arka camın üst kenarı daha yüksek olduğundan ölçüm arkaya düşüyordu. Artık yalnız sürücünün önündeki köşeler (x < göz − 0,15) sayılıyor ve kenar gözün 0,2-1,6 m önünde değilse göz tahminine dönülüyor. **Sahne kurulumu yeniden çalıştırılmalı.**


## Muavin çağrı ekranı: 6 satır, kayan liste ve kaydırma çubuğu (2026-10-06; derlendi, sahne batch modda yeniden kuruldu, play-mode'da denenmedi)

- Neden: aynı anda çok istek gelince 4 satır + 4 sn'de bir sayfa dönmesi yetersiz kalıyordu (kullanıcı isteği: daha fazla yolcu görünsün, slider gibi kaydırılabilsin).
- `ServiceCallDisplay`: `Rows` 6 (ekranda), `RowPitch` 0,034 m, `LetterSize` 0,032 m (harf 4 → 3,2 cm). Kurulum `Rows + 1` = 7 satır nesnesi yapar; yedek satır camın alt kenarının altında durur ve kaydırmada içeri kayar.
  - Kaydırma (liste satır sayısını aşınca): üstte 3 sn bekler, 1,6 sn'de bir satır aşağı adımlar (SmoothDamp 0,07 sn), sonda 3 sn bekler, 12 satır/sn ile üste geri kayar. Sığıyorsa kıpırdamaz. Adım sırasında satırlar birlikte kayar; üst satırın üstüne çıkan ve alt satırın altındaki satır bir satır aralığı içinde alfayla söner/yanar (yazı `TextMesh.color` alfası, Text3D shader vertex alfa kullanır; oklar `MaterialPropertyBlock` `_BaseColor` ile).
  - Ok ve çubuk malzemesi artık `RuntimeMaterials.UnlitTransparent` kopyası (alfa için); `_Color` da yazılır (yedek shader için).
  - Kaydırma çubuğu: camın sağ kenarında (x +0,262), 6 mm genişlik, yükseklik 5 × 0,034 + 0,032 = 0,202 m. Ray loş LED (×0,28), başparmak LED; boyu `görünür / toplam`, konumu `scroll / (toplam − görünür)`. Liste sığıyorsa ikisi de kapalı. Birim kare mesh (`BarMesh`, −Z'ye bakar, ok gibi) çalışma anında verilir, ölçek boyutu belirler.
  - Liste 0,25 sn'de bir toplanır (öncekiyle aynı), kaydırma ve yerleşim her karede (7 satır; değişmeyince hiçbir şey yazılmaz).
- `PlayerSceneSetup.SetupServiceCallDisplay`: satırlar `topY = ekran.y + 2,5 × pitch`'ten aşağı; koltuk no sağa yaslı x −0,175, ok x −0,145 (ölçek 0,8), istek x −0,115. Yeni `BoardLed` yardımcısı (ok / ray / başparmak: boş MeshFilter + Lit malzeme, editörde görünsün diye). `scrollTrack` / `scrollThumb` alanları reflection ile atanır.
- Eski sahneyle (4 satırlık diziler) de çalışır: görünür satır `min(Rows, dizi)`, satır aralığı ilk iki satırın y farkından; yedek satır ve çubuk yoksa yalnız o parçalar eksik kalır.

## Trafik otobüse çarpmıyor, düşen araba yola dönüyor, yolcu isteklerine üst sınır (2026-10-06; derlendi + batch play-mode probe)

- **Trafik - otogardaki / şeride taşan otobüse çarpma:** İki ayrı neden vardı.
  - `BusInTheWay` yalnız 30 m ileriye, 5 m aralıkla bakıyordu. Otoyol hızında durma mesafesi bundan uzun; yola dik duran otobüsün yol boyu ~5 m'lik kesiti iki örnek arasında kalabiliyordu. Yerine `ObstacleAhead`: oyuncuların bütün araçları (servis otobüsü, arabalar, otogarda duran otobüs; `Vehicle.All`, `Vehicle.HullBox` ile kutu) her adımda `GatherObstacles` ile toplanır. Menzil hıza göre `v²/8 + 20`, 30-130 m; adım 1,5 m. Aracın ön kenarı (yarı genişlik) kutunun eksenlerine izdüşürülüp 0,6 m pay eklenir. Yükseklik farkı 4 m'den fazlaysa sayılmaz. Engel hareket ediyorsa onun hızı lider hızı olur.
  - Takip modeli duran engele takip mesafesinin dışından yalnız 2 m/s² ile yavaşlıyordu (Python simülasyonu: 80 km/s üstünde algılansa bile çarpıyordu). Yeni kural: kapanma hızı varsa gereken yavaşlama `(v² − lider²) / 2(boşluk − 3)` 1,5 m/s²'yi aşınca hedef lider hızı, ivme `min(gereken × 1,2, 9)`.
  - `LaneFree` de `ObstacleAhead`'i kullanır.
  - Probe (Kırıkkale, otobüs km 0,4'e taşındı, 108 km/s araçlar sağ ve sol şeritte): otogarda paralel duran otobüs (yanal 7,3) - iki şerit geçti. 25° ile sağ şeride taşan - sağdaki 9 m önde durdu, soldaki geçti. Sağ şeride dik - ikisi de ~8 m önde durdu (sahnedeki otobüs 15 m, sol şeride 30 cm kalıyor; doğru). 122 km/s'de dik - ikisi de ~8 m önde durdu. Sağ şeritte paralel duran - sağdaki durdu, soldaki geçti.
- **Araba düşme kurtarması (`Car.CheckFallen`):** sahibi olan makinede (sürücü, sürücüsüzse sunucu) araba 1,5 sn'den uzun > 6 m/s düşüyor ve altında 400 m'de hiçbir collider yoksa rotanın en yakın noktasına, sağ şeride (yanal +3), yol yönünde konur, hızı sıfırlanır (`NetworkTransform.Teleport`). Sürülüyorsa tost. `ServerPark` ortak `Place`'i kullanır. Oyunda denenmedi.
- **Yolcu istekleri:** aynı otobüste açık istek sayısı `3 + 2 × oyuncu` (tek oyuncuda 5) olunca yeni istek 15-40 sn ertelenir. İlk istek gecikmesi 50-110 sn'den 50-200 sn'ye (sahnedeki 44 yolcuda da güncellendi): dolu otobüs binince istekler artık aynı dakikaya yığılmıyor. Oyunda denenmedi.
- Probe çalışması Unity'nin yeniden ürettiği varlıkları (rota prefabı, RuntimeMaterials, otobüs prefabları) değiştirmişti; hepsi commit'teki haline geri alındı.

## Trafik görgüsü: selektör/korna ile yol verme, tır "geç" sinyali, korna ve selektör karşılığı (2026-10-06; derlendi + batch play-mode probe)

- **Oyuncu sinyalleri (sunucu, `TrafficManager.ReactToPlayers`):** sürülen her oyuncu aracı (otobüs ve arabalar) için kornanın (`Vehicle.Horn`) ya da selektörün (`Vehicle.Flashing`) yükselen kenarı. Aracın rota konumu 0,3 sn'de bir `RoadGenerator.ProgressAlong(point, ref hint, ...)` ile bulunur (yeni overload, araca özel ipucu; otobüsün `routeHint`'i bozulmaz). Yoldan 25 m'den uzak ya da yola çapraz araçlar sayılmaz.
  - Aynı yönde, aynı şeritte (±2,3 m) en yakın araç: selektörde 160 m, kornada 90 m'ye kadar (`CarAhead`).
  - Sol şeritteyse (`MakeWay`): `yieldFor` 15 sn. Sağ şerit 25 m ileri / 12 m geri boşsa sağ sinyal ve geçiş; sinyal bitince de aynı kısa kontrol yapılır. Sonra 25 sn sağda kalır (`keepRightFor`; sollama kararı engellenir). Sağ şerit doluysa sinyal vermeden bekler, açılınca geçer.
  - Sağ şeritte tır, traktör ya da 72 km/s altı araçsa ve sol şerit 150 m boşsa: 4 sn sağ sinyal ("geçebilirsin", `courtesyFor`) ve hızını %20 / 2,5 m/s düşürür (sıfırın altına inmez). Diğer araçlar biraz hızlanır.
  - Siren çalan araçlar tepki vermez.
  - Eski `ServerHonk` kaldırıldı (yalnız otobüs kornasıyla çalışıyordu ve sağ şeritteki aracı sol şeride geçirebiliyordu). `BusSignals` artık çağırmaz.
- **Uzun far:** karanlıkta (`Darkness > 0,35`) sürülen aracın uzun farı açıkken karşı yönden 220-40 m'deki araçlar %75 olasılıkla bir kez selektör yapar (`FlashBackAtBeams`, araç başına bir kez).
- **Trafik kornası (`Complain`):** önündeki en yakın şey oyuncu aracıyken 15 m içinde 1 m/s altında 4 sn bekleyen araç kısa korna çalar (8-14 sn arayla tekrar). Oyuncu araya sert girip 5 m/s² üstü fren gerektirirse uzun korna ve selektör (8 sn bekleme).
- **Ağ ve görüntü:** `Car.flags`'e `FlagFlash` (16) ve `FlagHorn` (32). İstemcide (`UpdateLights`) bayrağın ilk görüldüğü andan iki kısa far yakma (0-0,28 ve 0,5-0,78 sn, `LitFlash` 64, far ×16). Korna: bayrağın yükselen kenarında aracın üstünde 0,55 sn'lik prosedürel ses (`BuildCarHorn`; araba 415/523 Hz, ağır araç 233/294 Hz), 250 m'den uzaksa çalınmaz.
- `ControlsHelp`: selektör satırına "sol şeritteki öndeki araca K / Y: sağa geçip yol verir".
- Probe (otobüs km 0,6'da, host sürücü): sol şeritte önde araç, sağ şeritte 37 m ötede başka araç (kendiliğinden geçmiyordu); selektörden 0,5 sn sonra sağ sinyal, 3 sn'de geçmeye başladı. Sağ şerit doluyken korna: sinyal yok, beklemede; şerit boşalınca sağ sinyal ve geçiş. Sağ şeritte yavaş tır + korna: 4 sn sağ sinyal, hız eksiye düşmedi (ilk denemede düşüyordu, düzeltildi). Yola dik duran otobüsün arkasında bekleyen araç önceki koşuda 4 sn sonra korna çaldı. Ses ve far yakma görsel olarak denenmedi; uzun far tepkisi denenmedi.
- Performans: oyuncu aracının rota konumu 0,3 sn penceresiyle aranır; yoldan 25 m+ uzaktaysa (otogar avlusu) bütün rotanın taranması (~28 bin nokta, Eskişehir) 3 sn'de bire sınırlı (`ProgressAlong(..., widen)`). Engel taraması yalnız bir oyuncu aracının menzildeki trafik araçlarında, 1,5 m adımla en çok ~87 örnek.

## İkram deposu: 3D seçim ekranı, tepsi, tezgâha tek tek dizme (2026-10-06; derlendi + batch play-mode probe ve görüntüler; fareyle tıklama denenmedi)

- **Akış:** orta kapıdaki ikram deposunda E (eli boş ya da tepsi elinde) → yalnız o oyuncunun ekranında 3D depo görünümü (`DepotPicker`). Altı açık koli yan yana, üstlerinde ürün adı (büyük harf) ve "kalan / kapasite", içlerinde kalan kadar ürün; altta oyuncunun tepsisi. Kolideki ürüne sol tık → tepsiye (uçarak), tepsidekine sol tık → kolisine. E (ya da Esc) kapatır; tepsi doluysa elde kalır, tost "tezgâhta yerlerine koy". Tezgâhta bir ürünün yerine bakıp E → tepsiden o üründen biri tezgâha (`CounterShelf` hayaletleri tepsideki bütün türler için gösterilir). Tepsi boşalınca eller serbest. Market kolisiyle depoda E eskisi gibi depoyu doldurur.
- **Eski kasa akışı kaldırıldı:** depodan "ikram kasası" (`CounterRefill`) alınamıyor (`TakeCounterRefillServerRpc` silindi). `CounterRefill` enum'u ve tezgâhtaki boşaltma kodu duruyor (eski durumdan kalan bir kasa için).
- **Veri (sunucu):** `DrinkType.Tray = 9` (servis edilemez). `PlayerController.trayItems` (`NetworkList<byte>`, en çok `TrayCapacity` = 8, eklenme sırasıyla), `heldDrink = Tray`. RPC'ler: `TrayPickServerRpc` (`RefreshmentStock.ServerTakeFromDepot`), `TrayReturnServerRpc` (`ServerReturnToDepot`), `TrayPlaceServerRpc` (`ServerPutBack`, tezgâhta yer yoksa ret). Tepsi başka yoldan elden giderse (düşme, sıfırlama, oyuncu çıkışı) üstündekiler depoya döner (`ServerDumpTray`). G tepsiyi bırakmaz (tost). Yeni `RefreshmentStock` yardımcıları: `DepotCapacity`, `CounterCapacity`, `ItemKinds`, `ItemAt`.
- **Görünüm ve performans:** sahne ilk açılışta bir kez kurulur, dünyanın 3000 m altında (`StageOrigin`), kapalıyken pasif. Oyuncu kamerasına URP overlay kamera olarak yalnız açıkken eklenir (dünya iki kez çizilmez; gölge ve post-process kapalı). Arkada %72 koyu yarı saydam perde dünyayı karartır; kendi nokta ışığı var (gece de aydınlık). Ürün görselleri koli başına kapasite kadar bir kez kurulur, sayıya göre aç/kapa; tıklama fizik değil sınır kutusu ışın testi. Açıkken `UiFocus.MenuOpen` → bakış/yürüme/tuşlar kilitli, imleç serbest; etkileşim istemi gizli; eldeki görsel gizli. Depodan 3 m uzaklaşınca, sürüşe geçince, düşünce ya da başka menü açılınca kapanır. Görüş açısı en/boy oranına göre altı koliyi sığdıracak kadar (52-80°).
- **Elde tepsi (`TrayVisual`):** sahibinde kameranın 48 cm önünde, 34 cm altında (oyuncu kamerası dikey 100°); diğerlerinde figürün önünde bel hizasında. 4 × 2 yer, ürünler 11 cm yüksekliğe / 7,5 cm tabana küçültülür. Liste değişince yeniden kurulur.
- **Modeller:** `Resources/DepotPicker/DepotCarton.glb` (koli; `Point_Front` işaretine göre kameraya çevrilir, 0,20 × 0,17 m'ye sığdırılır) ve `ServiceTray.glb` (uzun kenarı X'e çevrilir, 0,42 × 0,28 m). Yoksa primitif yer tutucular. Promptlar: `muavin-sim-assets/PROMPTS_2026-10-06_ikram_deposu_tepsi.md`. Sahne kurulumu gerekmez.
- `ControlsHelp`: depo ve tepsi satırı.
- **Probe:** 9 seçimden 8'i tepsiye girdi, depo sayıları düştü; bir su geri kondu (depo +1); tezgâhta 2 çay, 1 su, 1 kek kondu, dolu meyve suyu reddedildi; tepsi elden gidince kalan 3 ürün depoya döndü. Tezgâh istemi: "E Tepsiden çay koy (tepside 2, tezgâhta 1/3)". Görüntüler: depo ekranı (koliler, etiketler, tepsi), kararan dünya üstünde katman, birinci şahısta elde tepsi. **Denenmedi:** gerçek fareyle üzerine gelme/tıklama (batch'te fare yok), iki oyunculu senkron, model dosyalarıyla görünüm.
- **Modeller geldi (2026-10-06 18:15):** `muavin-sim-assets/Equipments/DepotCarton.glb` (440 üçgen, 0,20 × 0,17 × 0,111 m, `Point_Front` +Z: oyun 180° çeviriyor) ve `ServiceTray.glb` (920 üçgen, 0,42 × 0,28 × 0,038 m) `Assets/Resources/DepotPicker/`e kopyalandı; .blend kaynağı aynı klasörde. Probe görüntüsünde ikisi de kullanılıyor. Düzeltme: `TrayVisual.LocalBounds` artık mesh'in kendi sınırından ölçüyor (eğik kameranın önünde dünya AABB'si şişip eldeki tepsiyi küçültüyordu).

## Çay demleme, kahve, boş bardak toplama (2026-10-06; derlendi, sahne batch modda yeniden kuruldu, batch play-mode probe ve görüntüler)

- **Çay demleme (`RefreshmentStock` + `TeaKettle`):** tezgâhın çay bölümündeki çaydanlık artık ayrı etkileşimli (`KettleUse` kutusu, `TeaKettle`). Durum sunucuda: `KettlePhase` Empty → (E) Boiling 40 sn → HotWater → (E) Brewing 45 sn → Ready (12 bardak, `teaBrewedAt`). Taze 12 dk (`FreshSeconds`), sonra bayat: yine dökülür ama kalite 0,45. Ready'de E: taze ise bilgi, bayat ise dök + taze su kaynat. Çay standında E: bardak (tezgâhtaki çay stoğu artık boş temiz bardak) + çaydanlıktan dökme (`ServerPourTea`); çay yoksa bardak harcanmaz, neden yazılır. Çaydanlık biterse Empty + herkese tost. Başlangıçta Ready/taze.
- **Kalite:** `PlayerController.heldQuality` (sunucu; `nextQuality` elin değiştiği anda geçer). `Passenger.TryServe(drink, fill, quality)` ve `TryOffer` bonusu kaliteyle çarpar; bayat çayda "Bu çay bayatlamış ama..." Trolley tepsisi kaliteyi taşımaz (oradan gelen 1 sayılır).
- **Kahve (`DrinkType.Coffee = 10`, istenebilir, dökülebilir):** tezgâh 7 bölüm oldu, sonuncusu `CoffeeDispenser`: arkada makine (`CoffeeMachine.glb` ya da primitif), musluk ve hazır fincan (`Point_Cup`) koridora dönük, önde 4 kapsül (`CounterShelf`, counterCapacity 4; depoda 10, 8 TL). Boş elle E: makine boşsa kapsül harcayıp 9 sn'de kahve (`CoffeePhase.Brewing`), hazırsa al (elde kahve). Tepsiyle E: tepsiden kapsül koy (genel tezgâha dizme yolu). Kahve tezgâha geri konmaz. Depo ekranında 7. koli "KAHVE" (kapsüller).
- **Koridor yönü:** `CreateDispenser` artık `aisleSide` alıyor; kahve bölümü makineyi koridordan uzağa, fincanı/kapsülleri koridora koyuyor (Bus_Big'de koridor tezgâhın -Z tarafında). Model gelirse `Point_Cup` koridora döndürülür.
- **Boş bardak (`Passenger.consumable`, NetworkVariable<byte>):** servis/ikram sonrası yolcu 45-100 sn elinde tutar (sağ el, göğüs hizası), sonra boşu yanına bırakır (`DrinkTypes.EmptyFlag` 0x80 | tür; kolonya boş bırakmaz; zaten boş varsa yenisi gösterilmez). 150 sn'den uzun bekleyen boş: memnuniyet -0,04/sn (`/ Comfort`) ve arada "Şu boş ... alır mısınız?". Toplama: boş elle ya da tepsiyle yolcuya E (`CollectEmptyServerRpc`) → boş tepsiye (eller boşsa tepsi alınır), +1,5 memnuniyet (geç kaldıysa +0,5). Yolcu inince boşu gider. İstem: "E - boş kahve fincanı topla (tepsiye)".
- **Çöp (`GalleyBin`):** tezgâhın koridor yüzünde, ilk bölümün altında (zeminden 0,32 m, 0,32 × 0,4 m kutu); `GalleyBin.glb` ya da çelik plaka + yarık. Tepsiyle E: bütün boşlar atılır, tepsi boşaldıysa eller serbest. Depo ekranında tepsideki boşlar tıklanmaz ("çöp kapağına at"); tepsi elden düşerse boşlar depoya dönmez.
- **Görünüm (`GalleyAppliances`, RefreshmentStock spawn'unda eklenir, her peer):** çaydanlık ve makine üstünde 4,5 m içinde kameraya dönen durum yazısı ("Kaynıyor 25", "Taze çay · 9", "Bayat · 4", "Kapsül 3", "Kahve hazır"), buhar (`BusSpray.BuildMaterial`, kaynarken yoğun, taze çayda hafif, hazır kahvede), makinede hazır fincan. `DrinkVisual.CreateStock` (depo/tepsi/tezgâh görünüşü: boş çay bardağı, kapsül) ve `CreateEmpty` (boş bardak/fincan, grileşmiş şişe, buruşuk ambalaj).
- **Eski sahne uyumu:** `RefreshmentStock.Awake` eksik kalemleri (`Defaults`) ekler.
- **Modeller (prompt `muavin-sim-assets/PROMPTS_2026-10-06_kahve_cop.md`, tek prompt dört dosya):** `Models/equipments/CoffeeMachine.glb` (`Point_Cup`), `CoffeeCup.glb` (içi boş; sıvı kodla, DrinkProps'a eklendi: yükseklik 0,085, sıvı 0,012-0,07, çap 0,062), `GalleyBin.glb` (`Point_Front`), `Resources/DepotPicker/CoffeePod.glb`. Gelince sahne kurulumu gerekir (kapsül yalnız depo/tepsi için çalışma anında da yüklenir).
- **Probe:** taze çay q 1,0, bayat q 0,45; bayat çaydanlık → kaynıyor → (süre atlatıldı) su kaynadı → demleniyor → hazır 12; çay yokken bardak harcanmadı; kahve: kapsül 4 → 3, hazırlanıyor → hazır → elde; yolcu oturtulup kahve verildi, içip boş fincan bıraktı, tepsiye toplandı, çöpe atıldı, eller boş. Görüntüler: makine + fincan + buhar, kapsüller, 7 kolili depo, yolcunun yanında boş fincan. **Denenmedi:** gerçek oyunda süreler/denge, iki oyunculu senkron, model dosyalarıyla görünüm.
- **Modeller geldi (2026-10-06 19:23):** `muavin-sim-assets/Equipments/` → `CoffeeMachine.glb` (1.036 üçgen, `Point_Cup`), `CoffeeCup.glb` (1.388), `GalleyBin.glb` (328, `Point_Front`) `Models/equipments/`e; `CoffeePod.glb` (356) `Resources/DepotPicker/`e. Sahne batch modda yeniden kuruldu. Görüntü: makine musluğu ve hazır fincan koridora dönük, çöp kapağı tezgâh yüzünde, elde fincan, depoda kapsüller. Fincandaki kahve sütunu tabandan taşıyordu: DrinkProps kahve sıvısı 0,02-0,07, çap 0,055 (setup ve asset).

## Mola yerinde ön cam yıkama: kova, şampuan, fırça (2026-10-06; derlendi + batch play-mode probe ve görüntüler)

- **Kir hücreleri (`VehicleGlass.cs`, `Vehicle` artık `partial`):** ön cam kiri 16 × 10 hücre (`NetworkList<byte> glassDirt`, sunucu yazar, herkes görür; liste sunucunun ilk `ServerSoilGlass/WashGlass` çağrısında kurulur). `ServerSoilGlass` (her yere), `ServerWashGlass(miktar, taban)` (yalnız silecek süpürme alanı: alt dörtte üç, dış iki sütunun üst kısmı hariç; tabana kadar), `ServerScrubGlass(nokta, yarıBoyut, yarıçap, miktar)` (fırçanın çevresi, kenara doğru azalır). Değişen baytlar 0,5 sn'de bir, fırçada anında gönderilir.
- **`WindscreenFilm`:** kirlenme sunucuda hücrelere (böcek + çamur + yeni yol tozu `dustRate` 0,00035/sn otoyol hızında, her havada). Fıskiye + silecek artık süpürülen alanı en fazla %15'e indirir (`WashFloor`); üst bant, köşeler elle. Kir görüntüsü: hücrelerden çift doğrusal karışımla 192 × 112 maske × kir deseni (camı bir kez kaplayan UV, desen 1,6 tekrar), hücre değişince en sık 0,15 sn'de bir yeniden. `Dirt` = hücre ortalaması (HUD uyarısı "CAM KİRLİ (FISKİYE / MOLADA FIRÇA)").
- **Yıkama seti (`WashKit`, `WashKitPart`):** mola tesisi eklerinde (`TripManager.BuildWashKit`, `BuildRestStopExtras` sonunda), her peer'da: kapı işaretinden rota yönünde 2,8 m ileri, yoldan 1,5 m içeri (peron), kısa ışınla zemine oturur. Parçalar tetikleyici kutulu `Interactable`: kova, şampuan, yerde yatan fırça. Modeller `Resources/WashKit/WashBucket` (`Bucket_Water`, `Bucket_Foam` alt nesneleri), `ShampooBottle`, `WashBrush` (sap +Y, tutma ucu orijinde, 1,45 m); yoksa primitifler.
- **Durum (`TripManager`, sunucu):** `washWater`, `washFoam` (0-100), `washBrushHolder` (ulong). Kova E: boşsa doldur (fırça elde olsa da); fırça eldeyse daldır (köpük varsa köpüklü; su -8, köpük -14). Şampuan E: suya köpük 100. Fırça E: al / yerine koy; başkasındaysa ret. Set kurulunca su/köpük sıfırlanır; set yok olunca (mola bitti) fırça elden alınır (`ServerWashKitGone`).
- **Oyuncu:** `DrinkType.Brush = 11` (servis edilemez). `brushSoap` (0-100), `brushFoamy` NetworkVariable. Elde fırça: birinci şahısta sap elden öne-yukarı (58°), silerken ileri geri sallanır. Sahibi her karede `AimedGlass`: kamera ışını camın düzlemine dışarıdan, 4,2 m içinde, camın üstünde (`GlassDepth` NaN değil), oyuncu otobüsün dışında. Sol tık basılıyken 0,12 sn'de bir `ScrubServerRpc` → köpüklüyse 0,2, şampuansızsa 0,07 temizlik, yarıçap 0,32 m, köpük -3 (bir daldırma ~4 sn silme). Kuru fırça: tost. Ortalama %5'in altına inince "Ön cam pırıl pırıl!". Yerel köpük parçacığı + fırça hışırtısı. G fırçayı bırakır (sete döner). İstemler: cama bakarken "Sol tık basılı - ön camı sil (fırça %N)", değilken "Fırça elinde - ön camın önüne geç".
- `ControlsHelp`: yıkama satırı.
- **Prompt:** `muavin-sim-assets/PROMPTS_2026-10-06_cam_yikama.md` (tek prompt, üç dosya → `Assets/Resources/WashKit/`, sahne kurulumu gerekmez).
- **Probe (otogarda, set reflection ile kuruldu):** cam %85 kirletildi; fırça alındı, kova dolduruldu (fırça elde), şampuan, daldırma (su 92, köpük 86, fırça 100); camın sol yarısı alttan yukarı 40 darbeyle silindi: fırça 25 darbede kurudu (o zaman darbe başı -4; sonra -3'e indirildi), silinen hücreler 8-9 → 2-4, üst satırlar 8'de kaldı; istem "Fırça kuru - kovaya daldır"; fırça yerine kondu. Görüntüler: dışarıdan kirli/yarı temiz cam, sürücü koltuğundan kirli görüş, peronda set, birinci şahısta fırça cama uzanıyor. **Denenmedi:** gerçek molada set yeri (otogarda denendi), gerçek fareyle silme, iki oyuncu, modellerle görünüm.
- **Modeller geldi (2026-10-06 20:08):** `WashBucket.glb` (2.080 üçgen, `Bucket_Water`/`Bucket_Foam` ayrı), `ShampooBottle.glb` (970), `WashBrush.glb` (1.388, 1,45 m) `muavin-sim-assets/Equipments/` → `Assets/Resources/WashKit/`. Probe: modeller yükleniyor, kovada su ve köpük doldurunca açılıyor, fırça yerde yatıyor ve elde tutuluyor (görüntülerle).

## Kolonya dökme mini oyunu (2026-10-06; derlendi + batch play-mode probe ve görüntüler; gerçek fareyle oynanmadı)

- **Akış:** elde kolonya, oturan ve kolonya isteyen (ya da hiçbir şey istemeyen: ikram) yolcuya E → `ColognePour` açılır (yalnız o oyuncuda, depo ekranı gibi dünyanın 3000 m altında, oyuncu kamerasına overlay; `UiFocus.MenuOpen`'a eklendi, istem ve eldeki görsel gizli). Altta yolcunun avuçları (`Resources/ColognePour/CuppedHands`, bilekler `Cuffs` renderer'ına göre kameraya çevrilir; `Point_Bowl`), üstte şişe (`ColognePourBottle`, `Point_Spout`); yoksa primitifler. Başka bir şey isteyen yolcuya kolonya: eski anında servis (sunucu "yanlış" der).
- **Kontrol:** fare X → şişe ağzı ±0,2 m yana, fare Y → ağız avucun 0,18-0,36 m üstü (şişe ağzın etrafında döner). Sol tık basılı: şişe 125°'ye eğilir (260°/sn), 92°'den sonra damla akar (en çok 22/sn). E: dökülen varsa bitir ve ikram et, yoksa kapat; Esc: vazgeç. Avuç 26 damlada dolar → 0,6 sn sonra kendiliğinden ikram.
- **Otobüs hareketi:** yolcunun otobüsünün `BusInterior.RideLateral/RideLongitudinal`'i (yoksa oyuncununki). Eller (0,008 × ivme) ve şişe (0,014 × ivme) ayrı yaylarla sallanır, yol titremesi Perlin; düşen damlalar ivmenin %70'ini yer (`RideCarry`). Avuç yarıçapı 0,056 m (`Point_Bowl` düzleminden geçerken); 0,13 m aşağı düşen damla döküldü sayılır (sıçrama parçacığı).
- **Kalite:** `isabet^1,2 × lerp(0,4, 1, doluluk)` → `PourCologneServerRpc` → `Passenger.TryServe(Cologne, 1, kalite)` (bonus kaliteyle çarpılır). Yolcu: ≥0,85 "Oh, mis gibi! Eline sağlık.", ≥0,55 "Sağ ol... biraz döküldü ama.", altı "Her yere döktün, üstüm başım kolonya oldu!".
- **Probe:** durgun: 29-30 damla avuçta, 0-1 dökülen, ikram edildi. 3 m/s² sürekli virajda şişe ortada: hepsi döküldü; şişe alçakta (0,2 m) ve 7-10 cm telafiyle 29 avuçta, 0-1 dökülen (ilk ayarla 7/200 idi; zorluk düşürüldü). Görüntü: avuçlar, eğik şişe, düşen damlalar, avuçta biriken kolonya; virajda damlalar elin kenarından yere. Işık 1,1'e kısıldı (ten beyaz görünüyordu).
- Modeller (2026-10-06 21:21): `CuppedHands.glb` (3.800 üçgen), `ColognePourBottle.glb` (1.776) `muavin-sim-assets/Equipments/` → `Assets/Resources/ColognePour/`. Prompt: `PROMPTS_2026-10-06_kolonya_dokme.md`.

## Genel çöp toplama ve çöp poşeti (2026-10-07; derlendi + batch play-mode probe ve görüntüler)

- **Yere atılan çöp (`Passenger.floorTrash`, NetworkVariable<byte>):** oturan yolcu yolculukta 150-420 sn sonra, sonra 240-600 sn'de bir, %40 olasılıkla koridora çöp bırakır: 1 peçete, 2 gazete, 3 cips paketi, 4 çekirdek kabukları (`Passenger.TrashName`). 150 sn'den uzun kalırsa memnuniyet -0,03/sn ve arada "Yerler çöp içinde, bir poşet getirir misiniz?". Toplanınca +1 (geç: +0,4). Yolcu inince silinir. Servis boşları (`consumable`, bardak/fincan/şişe/kutu/kek ambalajı) olduğu gibi duruyor.
- **Yeri:** koltuğun hizasında koridorda (otobüsün yerel z'si |0,22|'ye kırpılır; koltuğun önü öndeki koltuğun altına düşüyordu), yukarıdan ışınla otobüsün `Floor*` çarpıştırıcısı (yoksa yolcu kökünün üstündeki en alçak otobüs yüzeyi; yolcu kökü kabin zemininin ~0,2 m altında), koridor halısı (`*Carpet*` renderer'ı, zeminden 12 cm içinde) varsa onun üstü. Yolcu 20 cm'den fazla kayarsa yeniden yerleşir. Görünüm `TrashVisual.Build` (`Resources/Trash/Trash_*` ya da primitifler).
- **Çöp poşeti (`DrinkType.TrashBag = 12`, servis edilemez):** `PlayerController.bagCount` (en çok `BagCapacity` = 12). Boş elle çöplü yolcuya E → poşet cepten çıkar, çöp girer; poşet eldeyken E ile ekleme; dolunca ret. Önce servis boşu, sonra yerdeki çöp alınır. Poşet elin yanında sarkar (`TrashVisual.BuildBag`, `Resources/Trash/TrashBag` ya da siyah küreler), doldukça 0,65 → 1,15 ölçek. Çöp kapağında E: poşet boşaltılır, eller serbest. G: boş poşeti kaldırır, doluyu bırakmaz.
- **Tepsiyle boş toplama kaldırıldı** (toplama artık poşete); tepside önceden kalan boşları çöpe atma yolu duruyor.
- İstemler: "E - boş kahve fincanı topla (çöp poşetine)", "E - Yerdeki cips paketi topla (çöp poşetine)", "Poşet dolu - tezgâhtaki çöp kapağına boşalt", çöp kapağında "E - Poşeti boşalt (N çöp)". `ControlsHelp` satırı güncellendi.
- **Probe:** yolcuya boş fincan + cips paketi verildi; boş elle ilk E: poşet elde, 1 çöp, fincan gitti; ikinci E: 2 çöp, cips gitti; çöp kapağı: eller boş. Görüntü: cips paketi koltuk hizasında koridor halısının üstünde; poşet elde (pencereden). Hatalar bulunup düzeltildi: ışın zeminin altından başlıyordu (otobüs dibine düşüyordu), yolcu yerleşirken koltuk minderine konuyordu, halının altında kalıyordu, koltuğun önü öndeki koltuğun altıydı.
- **Prompt:** `muavin-sim-assets/PROMPTS_2026-10-07_cop_toplama.md` (tek prompt, beş dosya → `Assets/Resources/Trash/`).
- **Modeller geldi (2026-10-06 22:35-22:38, `muavin-sim-assets/Trash/`):** `TrashBag.glb` (1.360 üçgen, 0,32 × 0,50 × 0,26), `Trash_Tissue` (720), `Trash_Newspaper` (674), `Trash_Chips` (780), `Trash_Seeds` (1.008) → `Assets/Resources/Trash/`. Görüntü: dördü halı üstünde gerçek boyutta, poşet düğümünden sarkıyor.

## Trafik çarpışması ve D/N/R vites kolu (2026-10-11; derlendi + batch edit-mode probe; oyunda oynanmadı)

- **Trafik çarpışması (`TrafficManager`):** sunucu her adımda oyuncu araçlarının gövde kutusunu (`HullBox`) ve trafik arabalarının kutusunu düz SAT ile karşılaştırır (bir adımlık kapanma payıyla, kinematik arabaya duvar gibi çarpılmadan önce). Darbe: kütleler (`Masses`, otobüs `TotalMass`), restitüsyon 0,2, sürtünme ≤0,35·j, temas noktasından dönme. Otobüse karşı impuls `Vehicle.Knock` (sahibine `KnockRpc`). Araba `Crash.Sliding` (kilitli teker: ileri 4,5, yana 8 m/s² × yol tutuşu; bariyer/refüjde 0,3 sekme) → `Dazed` 2,5-4,5 sn dörtlüler + %60 korna → `Rejoining` (en yakın şerit, yön düzelene kadar 3 m/s). Kayan araba başka arabaya çarpınca onu da savurur. `Car` struct: `across` short, yeni `yaw`/`spin` sbyte; `FlagSliding = 128`. Sunucu kendi arabalarını `sim`'den gösterir (senkron listeyi beklemez). Ses: `CrashRpc` (iki prosedürel klip). Misafir sürücüde otobüs pozu gecikmeli görüldüğü için ilk temas bir an duvar gibi hissedilebilir.
- **Vites kolu:** `VehicleDrivetrain.Select(±1)` (D→N her zaman, N→R yalnız dururken, N→D hıza uygun viteste ve otomatiğe dönerek), `Vehicle.DriverSelectGear`. `DashPanel`: `Control.GearSelector`, `Kind.Shifter`; `GearSelector.glb` koltuğun sağına (`gearSelectorOffset` (0,32, -0,62, 0,38): ileri, yukarı, sağ), R lambası → D lambası yönü otobüsün önüne çevrilir; kol mafsal (node orijini) etrafında ±16° yatar; `Lamp_GearR/N/D` kırmızı/turuncu/yeşil, kontak açıkken konumunki yanar. Kaide zemine kadar `GearSelector_Pedestal` kutusuyla iner (aşağı ışın, `Selector_Body` malzemesi). `PlayerController`: kola sol tık basılı → bakış donar, fare Y 70 px'de bir çentik (ileri R yönü, geri D); reddedilen yön yarım çentik geri gelinene kadar denenmez; R reddi "Geri vites için önce tam dur." Ctrl/Shift aynen duruyor.
- **Probe (Bus_Big, edit modda `DashPanel.Build` reflection ile):** kol (0,32, -0,62, 0,38)'de; kaide 0,67 m, zemin -1,28'e iniyor; R lambası D'nin 6 cm önünde; R pozunda topuz öne, D'de arkaya gidiyor; göz ışınıyla nişan kolu seçiyor (0,73 m). Mesh köşe taraması: kol ve kaide sütununda hiçbir kabin köşesi yok (koltuk sağ kenarı z 0,29, direksiyon 0,26). **Denenmedi:** play modda gerçek fareyle sürükleme, diğer otobüs gövdeleri (aynı kabinden türedikleri için benzer olmalı).
- **Prompt:** `muavin-sim-assets/PROMPTS_2026-10-11_vites_kolu.md`. **Model geldi:** `GearSelector.glb` (1.436 üçgen) → `Assets/Models/busses/dashboard/`, `DashModels.asset` bağlandı.

## Yolcu ve bagaj doğuş yerleri (2026-10-11; derlendi + batch play-mode probe ve görüntüler)

- **Sorun (probe, 40 yolcu/50 bagaj):** `WaitingPoint` 12 otogar noktasını `i % 12` ile tekrar kullanıyordu, ek sıralar 0,8 m geride → yolcular üst üste; bagajlar yolcunun 0,6 m önüne, 0,5 m arayla, rastgele açıyla 0,4 m yükseğe bırakılıyordu → 4 sn'de 17 devrik, 13 yolcunun içinde, birkaçı fizikle yola/otobüse fırlamış; yolcular devrik bagajların üstüne çıkıyordu. Yol kenarı durağı da otogar düzenini kullanıyordu.
- **Çözüm (`TripManager`, "The waiting crowd"):** durak çerçevesinde (x kaldırım boyunca, z içeri) modelin ön bekleme noktalarından başlayan 4 sıra (1,2 m arayla; kaldırım şeridi yürümek için boş). Her yolcu bir grup: kendisi kapı tarafında, bagajları yanında kapıdan uzağa doğru (`BaggagePickup.Size` genişlikleriyle), gruplar arası 0,75 m. Grup, merkeze en yakın boş yere konur: otogarda otobüsün ortası (bagaj bölmeleri), yol kenarında durağın `Point_BusDoor`'u; bagajsız yolcu (hemen biner) ön sırada kapının yanına. Kabul şartı: iki uç ve ortada zemin peron yüksekliğinde (±0,1 m, `Floor`: 1,5 m yukarıdan aşağı ışın, çatıyı almaz) ve yerden 0,25 m'den baş hizasına kadar kutuda (`OverlapBox`) yolcu/bagaj/oyuncu dışında katı bir şey yok (direk, bank, büfe, simitçi arabası, saksı). Yer kalmazsa eski noktalar. Bagajlar tabanı yerde, dik, kaldırıma dik ±6°, hızsız konur (`ServerAssign(code, position, rotation)`).
- **Probe:** 40 yolcu: doğuşta 0 çakışma, 0 devrik, 0 yolcu içinde bagaj; 4 sn'de hiçbir bagaj yerinden kaymadı. 19 yolcu/27 bagaj: aynı. Yol kenarı: 3 yolcu kapı işaretinin hizasında, kaldırımdan 1 m içeride. Kalan çakışmalar yalnız otobüs kapısında biniş sırasında (iç yolda karakter kontrolcüsü kapalı, yolcular birbirinin içinden geçiyor) - doğuşla ilgisiz, düzeltilmedi.

## Lastikler fizik adımının içinde, alt adımlarla (2026-10-11; derlendi + batch play-mode test pisti; oyunda sürülmedi)

- **Ne değişti:** `Vehicle.SolveTires` lastikleri fizik adımı (10 ms) içinde `TireSubsteps = 10` alt adımda çözer; gövdenin hızı ve dönüşü aralarda lastik kuvvetleri + o adımın diğer kuvvetleriyle (yerçekimi, süspansiyon, denge çubuğu, hava/yuvarlanma direnci, basma kuvveti - `AddedForce` ile toplanır) ilerletilir, toplam lastik kuvveti ve torku adım sonunda PhysX'e tek kuvvet+tork olarak verilir. `VehicleWheel.BeginTireStep / TireSubstep / EndTireStep` eski `ApplyTireForcesWithSpin`'in yerini aldı.
- **Lastik:** her iki yönde Pacejka geçici (relaxation length) modeli: yana sapma (`lateralSlip`, tan α) ve boyuna sapma (`longitudinalDeflection`, m; σx = 0,5 × RelaxationLength) örtük çözülür; tekerlek hızı boyuna sapmayla birlikte doğrusallaştırılarak çözülür. Durağanda ikisi de yay; 1,5-5 m/s altında %70 kritik sönüm (`LowSpeedDamping`). Kaldırılanlar: iki kırpma ("bir adımda kaymayı sıfırlayandan fazla değil"), yürüme hızındaki eski yana tutuş harmanı, `SlipReference` (2 m/s) hilesi.
- **Kuvvet noktası:** `pitchTransfer` ve `rollTransfer` otobüste (0,85/0,6 → 1) ve arabada (0,9/0,85 → 1) 1: kuvvetler temas noktasında. Araba denge çubuğu 2,6 → 0,5, ağırlık merkezi akslardan 0,12 → 0,22 m (bu hile yüzünden aşırı sertti).
- **Test pisti (otobüs Bus_Flagship 8 t, Car_Hatch, Car_Coupe; yüksekte düz ve %10 eğimli pist):** normal sürüş değerleri (hızlanma, fren, viraj g'si, şerit değiştirme) çözücü değişikliğiyle aynı kaldı. %10 yokuşta durup fren bırakılınca 10 sn kayma: 0,058/0,046/0,042 m (sadece alt adım) → 0,000 m (boyuna geçici model). Yatma: otobüs 1,9° → 3,2° (0,56 g), Hatch 0,6° → 2,5° (1,05 g), Coupe 0,5° → 2,2° (1,28 g); fren dalışı Hatch 1,1° → 1,4° (0,86 g). El freniyle dönüş 100 km/s (araba 36-53° kayma), otobüs 80 km/s sert manevra, 1,5 m düşme: hepsi kararlı, dik.
- **Not:** eski "yokuşta 15-17 m kayma" ölçümü test düzeneğinin hatasıydı (araç 0,9 m'den bırakılınca eğik gövde boyunca 0,3 m/s'yi aşıyor, otomatik tutma freni hiç devreye girmiyordu). Ayarlanmadı: tutuş arabalarda gerçekten yüksek (Hatch 1,05 g, Coupe 1,28 g; gerçek ~0,85/1,0), otobüs lastik sürtünmesi 1,4.

## Hızda direksiyon, iki konsol hatası (2026-10-11; derlendi, editör açık olduğu için ölçülmedi)

- **Direksiyon:** hızdaki teker açısı sınırı `atan(dingil × steerLateralAccel / v²)` idi - kaymasız saf geometri (arabada 100 km/s'de 2,5°, otobüste 80'de ~6°); lastik yana itmek için kayma açısı ister, tutuşun azı kullanılıyordu. Sınıra lastiğin tepe kayma açısı eklendi (`TirePeakSlipAngle`: araba 7°, otobüs 9°): araba 100 km/s ~9,5°, otobüs 80 km/s ~15°. `maxSteerAngle × highSpeedSteerShare` üst sınırı aynen. Beklenti (önceki ölçümler): tam direksiyonda tutuş sınırına (otobüs ~0,55 g, 3,2° yatma - devrilme yok) çıkar. Ölçülmedi.
- **"Rpc methods can only be invoked after starting the NetworkManager!":** `PickupInteractable.OnCollisionEnter` host başlarken (IsServer açık, nesne henüz spawn değil) çarpan bagajlar için ses RPC'si çağırıyordu → `IsSpawned` şartı.
- **"There are no audio listeners in the scene":** menü kamerası menü ekranları dışında dinleyicisiyle kapanıyordu; host/katılma/yükleme arasında ve otobüs değişiminde dinleyici yoktu. Artık menü kamerası kapanınca yalnız çizimi kapanır, dinleyicisi başka bir dinleyici olmadıkça açık kalır (`MainMenu.UpdateMenuEar`, 4 kez/sn).
- "Ran out of Graphics Ring Buffer space" editörün kendi uyarısı (oyun kodu değil).

## Oyun simgesi (2026-10-11)

- `Assets/Textures/Icon/MuavinSimIcon.png` (1024 px, saydam köşeli yuvarlak kare): gün batımında önden otobüs (kulak aynalar, turuncu LED tabela, mavi şerit) ve sağ altta tabağıyla ince belli çay bardağı; yazı yok (küçükte okunur). Kaynak: `muavin-sim-assets/icon/MuavinSimIcon.ps1` (PowerShell + System.Drawing; `-Out x.png -Size n`), PNG yanında.
- `Assets/Editor/GameIconSetup.cs` (InitializeOnLoad + menü "Muavin/Oyun Simgesini Ayarla"): içe aktarmayı sıkıştırmasız/mipmapsız yapar, `PlayerSettings.SetIcons(NamedBuildTarget.Unknown, ...)` ile varsayılan simge yapar (exe, pencere, görev çubuğu). Exe simgesi yeni build ile değişir.

## Simge Resources'a taşındı, Steam kütüphane görselleri, açılış animasyonu (2026-10-11; derlendi, oyunda görülmedi)

- Simge artık `Assets/Resources/Branding/MuavinSimIcon.png` (`GameIconSetup` buna bakar, mipmaplı/trilinear içe aktarır; Unity splash arka planını da intro rengine #0E1016 çeker). Kaynak betik `muavin-sim-assets/icon/MuavinSimArt.ps1` (`-Kind icon|capsule|wide|hero|logo`, `-Font ...Rubik.ttf`; Türkçe harfler kodla - PS 5.1 BOM'suz betiği ANSI okur), çıktılar `MuavinSim_*.png`.
- Steam: oyun zaten Steam dışı kısayol ("Muavin Sim", appid 4285222024, simge alanı boş → simge exe'den). Kütüphane görselleri `D:\Steam\userdata\173438028\config\grid\` içine: `4285222024p.png` (600×900), `4285222024.png` (920×430), `_hero` (1920×620), `_logo` (1280×480). Steam yeniden başlayınca görünür; simge yeni build alınınca exe'den gelir. App ID 480 olduğu için oynarken arkadaş listesinde hâlâ "Spacewar".
- `IntroSplash` (Assets/Scripts): her açılışta bir kez (batch modda yok), ~2,6 sn, tuş/tık/pad atlar: koyu ekranda simge soldan gelip frenle durur, yaylanır + hava freni sesi (`ProceduralAudio.AirHiss`), yol çizgisi, turuncu ışıltı, "MUAVİN SİM" harf harf (SİM turuncu), simgede parıltı, "ŞEHİRLERARASI YOLCULUK", solarak menü. Kanvas sortingOrder en üst, arka plan tıklamayı tutar.

## Lastik sesi, otobüs vitesleri, siren, ses cihazları (2026-10-11; derlendi; WASAPI ayrıca test edildi; oyunda denenmedi)

- **Lastik kayma sesi:** `ProceduralAudio.TireSqueal` - dikişsiz 2 sn döngü (ton/titreşim/takırtı döngüye tam sayıda sığar ve zamandan hesaplanır, gürültü dairesel filtreli). Eski klip son 50 ms'yi yanlış yöne harmanlıyordu (döngüde tık). `VehicleWheel.Slide` (0-1): tepe kaymasını aşan boyuna kayma (patinaj/kilit, dururken patinaj dahil) ya da tepe açısını aşan yanal kayma. `Vehicle.TireSlide` = en kötü teker; sahibi `netTireSlide` (byte) ile yollar. `BusSkid` (tüm araçlar) artık bunu kullanır (otobüs perdesi 0,8, araba 1,0); izler kendi makinede her tekerin kendi kaymasıyla. Trafik: `TrafficManager.UpdateSqueals` - savrulan (FlagSliding) ya da 6,5 m/s²'den sert yavaşlayan (0,25 sn gecikmeli hıza karşı - istemcide hız 5 Hz'de sıçrar) en yakın 3 araca aynı döngü.
- **Otobüs vitesleri:** Shift/Ctrl otobüste yalnız ileri viteslerde (`VehicleDrivetrain.ShiftWithinDrive`, manuel); N/R'deyken basınca "vites kolunu kullan" tostu. Boş ve geri yalnız vites kolundan. Arabalar aynen. `ControlsHelp` güncellendi.
- **Siren:** tam ses yarıçapı 25 → 12 m, düzey 0,55 → 0,3 × efekt sesi.
- **Ses cihazları (ayarlar → "Ses çıkışı", "Mikrofon"):** `AudioDevices` (Assets/Scripts/Audio). Giriş: `Microphone.devices`'tan seçilen kaydedilir; `CabinVoice` artık `AudioDevices.InputDevice` kullanır (eskiden hep ilk cihaz). Ayarlar açıkken mikrofon seviye çubuğu. Çıkış: Unity'de cihaz seçme API'si yok - `AudioListenerTap` (her etkin dinleyicide) son karışımı `OnAudioFilterRead`'de alır, Unity'nin kendi çıkışını susturur, `WasapiOutput.Player` (COM/WASAPI paylaşımlı mod, float, AUTOCONVERTPCM ile Windows dönüştürür; ~60 ms tampon, birikirse eskiler atılır) seçilen cihaza çalar. Ana ses yönlendirmede tap'te uygulanır, `AudioListener.volume` 1 tutulur (`SetMasterVolume`). Cihaz giderse varsayılana döner + tost. Batch modda kapalı.
- **Test:** `WasapiOutput` Unity'nin Mono'su (32 bit) ve 64 bit .NET ile ayrı konsol programında: 8 çıkış cihazının hepsi listelendi, açıldı ve gerçek zamanlı hızda (~47.5-49.5 bin kare/sn) tüketti (sessiz veriyle). Unity içindeki tap ve oyun içi dinleme denenmedi.

## Lastik sesi katmanlı ve parametreli (2026-10-11; derlendi, oyunda dinlenmedi)

- `TireSoundMixer` (Assets/Scripts/Vehicles): simülasyon oyunlarındaki gibi (Assetto Corsa'nın lastik olayları) üç dikişsiz döngü, parametrelerle karışır: **scrub** (`ProceduralAudio.TireScrub`, tutuş sınırında 0,6-1× tepe, grenli hışırtı), **squeal** (`TireSqueal`, artık iki tonlu; 1-2,5× tepe, ulumayı kayma ve sürtme hızıyla tizleşir), **skid** (`TireSkid`, 1,8×'ten itibaren, pürüzlü takırtılı uğultu, daha kalın). Parametreler: normalize birleşik kayma (`VehicleWheel.CombinedSlip`, kayma oranı/tepe ve tan α/tan tepe birlikte; 1 = tepe), temas yüzeyi sürtme hızı (`SlipSpeed`, m/s - perde ve sürtme kapısı; dururken sarılmış lastik ses vermez), yük (`LoadShare`, √ ile 0,6-1,35 kazanç), kayan teker sayısı. Hızlı giriş (~50 ms), yavaş sönüş; otobüs/kamyon perdesi ×0,78.
- `Vehicle.Tires` (struct `TireSound`): en çok çalışan teker; sahibi `netTireSound` (uint: kayma, sürtme hızı, yük, kayan sayısı - birer bayt) ile yollar, yalnız duyulur değişimde. `TireSlide` (izler) bundan türer.
- Trafik: savrulan araçta tekerler kilitli → sürtme hızı = kayma hızı, kayma 1 + 1,8 × hız oranı (hızlıyken skid, yavaşlarken squeal); acil fren 1,2 / 1,5 m/s (ABS cıyaklaması). En yakın 3 araca birer karıştırıcı taşınır.

## Lastik döngüleri gerçek kayıtlara göre, daha yüksek (2026-10-12; derlendi; C# üreticileri Unity dışında WAV'a çıkarılıp ölçüldü; oyunda dinlenmedi)

- Örnekler `Assets/Resources/Audio/*.mp3` (4 kayıt: iki drift, iki cıyaklama; oyunda kullanılmıyor - Resources'ta oldukları için build'e girer). Ölçüm (scratch venv: miniaudio+numpy): enerji %90+ 600-1500 Hz, 2,5 kHz üstü ~0; tek güçlü ton 730-1120 Hz (zayıf oktav), drift'te iki ton (969/1184), perde ±%5-10 yavaş gezinme (0,8-3 Hz), genlik dalgalanması derin (~0,55) 3-8 ve 15-28 Hz. Eski sentez fazla tiz hışırtılıydı.
- `ProceduralAudio`: `NarrowNoise` (her kenar 3 kat filtre, 18 dB/oktav), `Wander` (iki kez alçak geçiren düzgün rastgele gezinme), `TireSqueal` (1000 + 1220 Hz, PM titreşim 2,2 rad, ±50/40 Hz 0,5 Hz gezinme, %16 bant gürültüsü, 6,5 Hz + 22 Hz dalgalanma), `TireSkid` (730 Hz, güçlü oktav, 480-1100 Hz gürültü, 5,5 Hz × 20,5 Hz takırtı), `TireScrub` (420-1300 Hz grenli + 880 Hz hafif vınlama). C# çıktısı ölçüldü: cıyaklama bantları 54/42/4 %, perde 947-1055, dalgalanma 0,62; kayma 732 Hz, %84 600-1000 Hz; döngü sıçramaları normal adımların p99'unun altında.
- `TireSoundMixer`: kazançlar 0,22/0,34/0,3 → 0,5/0,8/0,75, klip tepe 0,7 → 0,9, tam ses yarıçapı 6 → 10 m (160 m'ye kadar duyulur).

## Lastik sesi daha yüksek + konumlu + chirp; araba egzoz patlamaları; frende vites düşürme (2026-10-12; derlendi; klipler Unity dışında ölçüldü; oyunda denenmedi)

- **Lastik:** döngüler `ProceduralAudio.Thicker` (tanh yumuşak kırpma) ile yoğunlaştı (cıyaklama RMS 0,20 → 0,31, aynı tepe, dikişsiz); kazançlar 0,6/1,0/0,95, tam ses 14 m (180 m'ye kadar). Ses en çok kayan tekerden gelir (`Vehicle.TireSound.Where`, kendi makinede; diğerlerinde tekerlerin ortası, `TireSoundMixer.Place`). Ani tutuş kaybında (0,2 sn içinde <0,85'ten >1,3×'e, sürtme >1,5 m/s) kısa "cık" (`TireChirp`, 0,2 sn, 1180 → 920 Hz kayan uluma).
- **Egzoz (yalnız arabalar, `CarExhaustPops`, `BusExhaust.AddExtras` ekler):** `Point_Exhaust`'tan, senkron vites/gaz/devirden (herkes duyar). Yüksek devirde gaz açıkken vites büyütme → 1-2 patlama; yüksek devirde gaz aniden kesilince devirle 0,35-1,3 sn çıtırtı dizisi (arada patlama); gazsız inişte devir yüksekken ara ara çıtırtı; gazsız vites küçültmede çıtırtı. Rally en çok, Coupe orta, Hatch en az. Sesler: `ExhaustPop` (130-180 → 50-65 Hz düşen bas + çatırtı + boru uğultusu, 4 çeşit), `ExhaustCrackle` (4-9 düzensiz mini patlama, 5 çeşit), perde ±%15.
- **Frende vites düşürme (tüm araçlar, otomatik modda):** `VehicleDrivetrain.BrakeInput` (yalnız fren pedalı) ve `BrakeAssist` (pedal yarıdan sert ya da 1-2,5 sn tutulan fren). Destekteyken vites yükselmez (yalnız %95 devirde), vites devirin %60'ında (rölanti-kırmızı arası) düşürülür, alt vites %85'i aşmayacaksa; değişim süresi ×0,45. Manuel modda dokunulmadı.

## Egzoz: "çat pat", daha yüksek, 2-step (2026-10-12; derlendi; klipler Unity dışında ölçüldü; oyunda denenmedi)

- `ExhaustPop` yeniden: 0,16 sn, 0,2 ms'de tepe; parlak çatlama (1,1-8 kHz, 8 ms) + orta frekans vuruşu (280-1300 Hz dar bant) + kısa düşen bas (14 ms) + borunun çınlaması; `Thicker` 2,4. Ölçüm: <300 Hz %10, 300-2000 %60, >2 kHz %30 (eskisi %70 bas, tok). Çıtırtı daha keskin ve yoğun (`Thicker` 1,9).
- `CarExhaustPops`: tam ses yarıçapı 4 → 8 m (250 m'ye kadar), patlama ve çıtırtı ×1,6 (`Loud`). **2-step:** gaz %85 üstü ve hız < 1,5 m/s (el freni/fren ya da boşta; kalkışın ilk anı da) → 45-100 ms arayla patlama, ara ara çift; **devir sınırı:** sürerken gaz %85 üstü ve devir %96 üstü → 70-160 ms arayla. Model karakterine göre sıklık.

## Egzoz tok ve seyrek; yüksek hızda vites/gazda gövde sallanması (2026-10-12; derlendi; batch test pisti; oyunda denenmedi)

- **Egzoz:** `ExhaustPop` tok: düşen bas (105-140 → 42-52 Hz, 35 ms) + orta vuruş (280-1300 Hz, 20 ms) + kısa çatlama kenarı (4 ms); ölçüm <300 Hz ~%52, 300-2000 ~%46, >2 kHz ~%2. `ExhaustCrackle` 2-4 derin patlama. Sıklık: 2-step 140-260 ms (4-7/sn), çift %8-18; devir sınırı 200-400 ms; gaz kesince 220-450 ms arayla çoğunlukla tek patlama (%60); gazsız iniş 0,8-1,8 sn, %20×karakter; gazsız vites küçültmede tek patlama.
- **Sallanma (test pisti):** hiçbir teker kalkmıyordu; vites geçişinde ve gaz aç/kapa anında tork bir adımda sıfır↔tam değişiyor, kuvvetler temas noktasında olduğu için çömelme bir anda bırakılıp gövde ~1,8 cm çöküp ~2 Hz'de sallanıyordu (~1 sn). Düzeltme: `VehicleDrivetrain.shiftTorqueFill` (arabada 0,5 - vites sırasında torkun yarısı yumuşak çukurla aktarılır; otobüste 0, AMT), vites sonrası tork rampası (`torqueRamp`, max(0,15, shiftDuration × 0,6) sn), gaz yumuşatma 0,2 sn (`easedThrottle`), araba sönümü 0,45 → 0,55, anti-squat/anti-dive: `pitchTransfer` araba 0,7 / otobüs 0,8 (önceki "1 = gerçek" yanlıştı - gerçek süspansiyon geometrisi yunuslamanın bir kısmını taşır). Coupe: en büyük dikey hız 0,125 → 0,072 m/s, yunuslama 0,054 → 0,025 rad/s; vites anı sallanma RMS ~yarıya.
- Not: test pisti 3 km; ~300 km/s'de kenardan düşüyordu (o "patlama" test hatası).

## Yüksek hızda yokuşta zıplama / "yere yapışma" (2026-10-12; derlendi; Unity açıktı, test edilmedi)

- `Vehicle.KeepOnGround` dünyaya göre yukarı hızı 1,5 m/s ile kesiyordu: 150 km/s'de %3,6, 200'de %2,7, 250'de %2,2 üstü yokuşta araç yolu izleyemiyor, her adım aşağı itilip süspansiyonla yola çarpıyor (zıplama), çok hızlıyken sürekli bastırılıp sürünüyordu (yapışma). Düz test pistinde görünmez. Artık sınır gövdenin yukarısı (yola dik) boyunca hıza uygulanır.
- 3× yerçekimi tekerlerin yarısı kalkar kalkmaz değil, 0,4 sn havada kalınca (tepe aşarken hafifleyen araç çarpılıp sekmesin).
- Önceki turdaki (vites tork dolgusu, anti-squat) düzeltmeler test pistinde sallanmayı yarıya indirdi ama yoldaki asıl sorun büyük olasılıkla bu sınırdı.

## Boran RS ~200 km/s'de zıplama: yol modelindeki keskin tepeler (2026-10-12; derlendi; batch testte gerçek rotada sürüldü)

- **Sebep:** Ankara-Eskişehir yol modellerinin dikey profili düz parçalardan oluşuyor; ~240 m'de bir eğim birkaç metrede %1,5-3 kırılıyor (gerçek yolda yüzlerce metrelik dikey kurba olur). Örn. 5667 m: %+1,9 → %-0,6, ~4 m'de (R ≈ 160 m). R < v²/g olunca araba havalanır: 160 m için ~143 km/s üstü. 200 km/s'de ön tekerler 7,7 cm'lik sarkma payını bitirip yerden kesiliyor, sonra dört teker ~0,15 sn havada, 8-10 kN ile iniş. Otobüs bu hızlara çıkmadığı için yalnız hızlı arabalarda (en çok Boran RS) görülüyordu. Rota merkez çizgisi (`RoutePath.points`) bunu göstermiyor; yalnız yüzey taramasında görünüyor. Batch tarama (ilk 74 km): R<500 m tepe 33, çukur 34; R<160 m 1 tepe + 3 çukur.
- **Düzeltme:** `VehicleWheel.SmoothGround`: hızda tekerin zemini ileride/geride ±hız × 0,25 sn (en fazla 16 m) boyunca 7 ışınla eşit ağırlıklı ortalanır (200 km/s'de ~28 m, tepe ≈ 1 km yarıçapı). Düz/sabit eğimde etkisi yok; 0,5 m altında (≈7 km/s altı) kapalı; bir yan ışın 5 cm + mesafenin %4'ünden fazla saparsa (kaldırım, araç, köprü sonu) ya da normali farklıysa tekerin kendi ışını sayılır.
- Ölçüm (aynı tepe, 204 km/s): önce 30 adım havada teker; üçgen pencere ±5,6 m hâlâ 22; kutu 17 m hâlâ havalandı; kutu 28 m: 0 adım havada, tepe üstünde en düşük teker yükü ~%50 (hafif süzülme).
- Düz pistte ayrıca: vites sonrası tek sekme (~7 mm, 1 sn içinde söner) ve W bas-bırak her seferinde küçük yunuslama - normal, dokunulmadı.
- Kalıcı çözüm yol modellerinde dikey kurba (Blender tarafı); o yapılırsa bu yumuşatma zararsız kalır.

## Arabalarda gaz/vites anında gövde sekmesi (2026-10-12; derlendi; batch düz pistte ölçüldü)

- Kullanıcı: zıplama gaza basınca / vites atınca (editör, tek kişi). Ölçüm sürücü başı noktasında dikey hız, Rally 0→200 + 200'de 1,2 sn gaz / 0,8 sn bırak.
- Değişiklik (tüm arabalar): `pitchTransfer` 0,7 → 0,4 (güçlü anti-squat/anti-dive), `suspensionDamping` 0,55 → 0,7, `shiftTorqueFill` 0,5 → 0,85 (çift kavrama gibi devir).
- Rally: vites sekmesi RMS 0,0345 → 0,0121 m/s (tepe 0,081 → 0,028), gaz bas-bırak 0,0274 → 0,0158 (tepe 0,068 → 0,040). Coupe: 0,0278 → 0,0095 / 0,0228 → 0,0137. Ayrı ayrı: yalnız sönüm 0,8 neredeyse etkisiz; dolgu 0,85 vitesleri ~%35; pitchTransfer en etkili.
- Yan etki: boyuna yük aktarımı yaylardan daha az geçer (frenle önün yüklenmesi / gazla arkanın yüklenmesi biraz azalır).

## Geliştirici ek gücüyle (+hp/+Nm) yüksek hızda sekme (2026-10-12; derlendi; batch düz pistte ölçüldü)

- Kullanıcı: normal güçte sorun yok, yalnız ayarlar panelindeki "+100 hp / +100 Nm" ile güç artırınca 200 civarında gaz/viteste zıplıyor. +1000/+1000 (1620 hp) 200 km/s'de ~1 g, +2000 ~2 g çekiş: gövde her vites ve gaz değişiminde yunuslıyor, +2000'de ön teker kalkıyordu (şahlanma).
- `Vehicle`: ek tork artık motorun o anki tork payıyla (`drivetrain.Torque / CurveTorque`) - gaz yumuşatma, turbo, vites dolgusu ve rampası üzerinden; önce ham pedalla tek adımda geliyor/gidiyordu. Ek güç varken `pitchTransfer` güç oranıyla küçülür (`pitchNow`; taban hp / toplam hp ve 1/(1 + ek tork/800)) - asıl etkili olan bu.
- `VehicleDrivetrain`: gaz bırakınca tork da `ThrottleEaseSeconds` (0,2 sn) içinde söner (dal `easedThrottle`'a bakar, turbo da); devir sınırlayıcı son 250 devirde yumuşak (`(redline + 100 - rpm) / 250`), önce kırmızıda 0 ↔ tam saniyede ~10 kez. Yeni `CurveTorque`.
- Ölçüm (sürücü başı dikey hız tepe, m/s): +1000 vites 0,093 → 0,012, gaz bas-bırak 0,199 → 0,031; +2000 vites 0,087 → 0,006, gaz 1,72 → 0,021 (teker kalkması yok). Normal güç değişmedi (0,029 / 0,036). İlk iki değişiklik tek başına çok az etkiliydi.
- ASR (tekerde 1 kHz'de %30 kesme) dokunulmadı: kaymayı sabit tutuyor, gövdeye yansımıyor.

## Arabaların motor sesleri birbirinden farklı (2026-10-12; derlendi; döngüler Unity dışında WAV'a çıkarılıp ölçüldü; oyunda dinlenmedi)

- Önce: üç araba da otobüsün dizel V8 döngülerini (1200 devirde "kayıtlı", kayıtlı dizel rölanti, takırtı, homurtu, pnömatik vites tıslaması) kullanıyordu, yalnız perde (×1,9-2,3) farklıydı; 7000 devirde perde Unity'nin 3× sınırına dayanıp üçü aynı sesi veriyordu.
- `ProceduralAudio.CarEngine` + `CarEngineLayout` (3000 devirde kayıtlı, 2 sn, 50 tam çevrim, dikişsiz): silindir sayısı, ateşleme zamanları, silindir güçleri (V8'de sağ/sol sıra dengesizliği → homurtu, 5 silindirde dalgalanma), darbe tınısı, hırıltı gürültüsü, motor dereceleri, tanh sürüş. Motor tarafı + egzoz tarafı iki döngü.
  - Şimşek GTi (`Car_Hatch`): sıralı 4 turbo - tiz, vızıltılı. Kartal GT (`Car_Coupe`): cross-plane V8 - derin, homurtulu. Boran RS (`Car_Rally`): sıralı 5 turbo - dalgalı, ikisinin arası.
  - Ölçüm (3000 devir): ateşleme tonu 100 / 200 / 125 Hz; spektral ağırlık merkezi motor 1576 / 597 / 1317 Hz; ritim V8 25 Hz, I5 25-50-75 Hz.
- `VehicleEngineAudio`: arabada (`GetComponentInParent<Car>`) bu döngüler; kayıtlı dizel rölanti, takırtı, homurtu ve vites tıslaması yok; egzoz alçak geçireni ×2,6 (açık egzoz). `Car.cs` sesleri: perde ~1 (1,05 / 0,95 / 1), parlaklık 2,4 / 1,5 / 1,9, egzoz 0,8 / 1,7 / 1,25, turbo 1,5 / 0,35 / 1,7. Otobüs sesi değişmedi.

## Sefer puanı, hat itibarı ve rekorlar; şirket: yıpranma, bakım, hatlarda ekipli otobüsler; muavin üniformaları (2026-10-12; derlendi + batch play-mode probe ve ekran görüntüleri; kariyer probe öncesi yedeklenip sonra geri yüklendi; oyunda oynanmadı)

- **Puan (`Trip/TripRating.cs`)**: host raporda 4 not hesaplar (`TripReport` yeni alanlar: `lineIndex`, `checkedTickets`, `punctuality/comfort/service/rules`, `stars`): Dakiklik (gecikme, geç varış, kaçan durak, bırakılan yolcu), Konfor (ortalama memnuniyet), Hizmet (%40 bilet, %35 bagaj, %25 olaylar), Kurallar (hız cezası, polisten kaçma, takograf, sinyalsiz). Yıldız = 1 + 4 × ağırlıklı ortalama (0,3/0,3/0,25/0,15), yarım yıldıza yuvarlanır. Yolcu yorumları her eşte aynı tohumla seçilir (gönderilmez), yıldızı yorumun tonuna uyar.
- **Hat itibarı (`Career/LineStanding.cs`, anahtar `Lines.Standing`)**: hat başına itibar (50'den başlar), en iyi yıldız/kazanç, sefer sayısı. Sefer: itibar += (yıldız − 3) × 4. Etki (host'un kariyeri): talep ×0,7-1,3 (`TripManager.Demand`), bilet ×0,9-1,15 (`farePerTicket` iki yerde). Rekor raporda gösterilir.
- **Rapor (`TripHud`)**: rapor paneli sola kaydı, sağında "Yolcu değerlendirmesi" paneli (çizilen yıldızlar `UiStars.cs` - Rubik'te ★ yok; notlar, itibar değişimi, rekor, 3 yorum, şirket hatlarının geliri, "Şirket" düğmesi). Hat listesinde itibar.
- **Şirket (`Career/Company.cs`, anahtarlar `Company.Fleet`, `Company.Assign`)**:
  - Yıpranma: otobüs başına durum (1 yeni) ve km; ömür 3500 km × √güvenilirlik. Oyuncunun seferi `FinishTrip`'te hat uzunluğu kadar yıpratır. Etkiler: arıza sıklığı ×1-3 (`BusEngine`), konfor ×0,8-1 (`Passenger.Comfort`), satış ×0,55-1 (`Fleet.ResaleValue`). Bakım: yıpranma × max(fiyat, 20 000) × %12. %15 altı hatta çıkmaz.
  - Hatlar: seferdeki dışındaki otobüsler açık bir hatta ekiple konur (Çaylak 2 000 / Tecrübeli 6 000 / Usta 15 000 TL işe alım; maaş taban + km başı; bilet toplama %82/92/98; yıpratma 1,25/1/0,8; hattın itibarına (yıldız − 3) × 1 sefer başı: 2,6 / 3,5 / 4,3). Gerçek zamanla sefer yapar: süre = uzunluk / 75 km/s + 8 dk biniş. `Settle()` geçen süreyi (en fazla 2 sa) öder: sefer başı yolcu = talep × itibar (koltukla sınırlı) × 0,8-1,1, eksi maaş ve yakıt; yıpranmış otobüste arıza şansı (gelirin yarısı + 600 TL). Host'ta: her rapor açılışında ve şirket ekranı açılınca. Aynı anda en fazla max(1, seviye / 2) otobüs.
  - Probe (2 sa, Polatlı'da usta + Sincan'da çaylak): +44 040 TL; Polatlı 1 sefer, itibar +1,3; Sincan 6 sefer, itibar −2,4.
- **Ekran (`Career/CompanyMenu.cs`)**: filo (durum, ne yaptığı), seçilen otobüs (durum çubuğu, km, hat ve ekip seçimi, sefer başı tahmini net ve süre, hatta koy / hattan çek / bakım / seferde kullan), hatların itibarı, üniforma. Raporun yanından ve galeriden ("Şirket") açılır. Yalnız host yönetir.
- **Üniforma (`Career/Uniforms.cs`, `Profile.Uniform`)**: Klasik, Lacivert (Sv 3), Bordo (Sv 5), Zümrüt (25 sefer), Gece mavisi (bir hatta itibar 80), Altın muavin (bir hatta 5 yıldız). `PlayerNetInfo` ağdan gönderir, `HumanAppearance.SetUniform` yelek/kravat (`Muavin_Vest`/`Muavin_Tie` materyalleri) ve gömleği boyar; Klasik'te blok temizlenir.
- `SaveVault` yeni anahtarları kaydeder; `CareerProgress.DevReset` itibar, şirket ve üniformayı sıfırlar.
- Denge notu: kısa hatta (Mamak) oyuncu seferi ~2 800 TL iken bir usta ekip Polatlı'da sefer başı ~19 600 TL net getiriyor - otobüs alma ve işe alım maliyetiyle dengeleniyor; oynayarak bakılmalı.

## Rota modelleri v4 (gerçekçilik): dikey kurbalar, dever, doku, levha, çevre (2026-10-12; batch sahne kurulumu + play-mode probe: tarama, 200 km/s sürüş, görüntüler; oyunda sürülmedi)

- Kaynak: `muavin-sim-assets/RAPOR_2026-10-12_rota.md` (prompt `PROMPTS_2026-10-12_rota_gercekcilik.md`). Eski glb/json: `%LOCALAPPDATA%\Temp\claude\old_routes_before_realism\`. Yeni AE P1-P4B + Kırıkkale v2 `Assets/Models/environment/` üstüne kopyalandı, `PlayerSceneSetup.SetupPlayer` batch'te çalıştı (AE 225,4 km, eklem boşlukları 0,00 m; Kırıkkale 74,4 km).
- Şerit taraması (1 m, ±6 m eğim farkı): AE R<500 tepe/çukur 2/3 (önce ilk 74 km'de 33/34), hepsi ilk 1 km'de (otogar çıkışı kaldırım/rampa); Kırıkkale 3/2, ilk 2 km'de. Açık yolda en kötüler ~550-700 m bu ölçümle (rapor merkez çizgide ≥ 1150 m şehir içi, ≥ 4000 / 2500 m açık yol).
- Boran RS 200 km/s, 60 sn (AE 30, 86, 150 km; Kırıkkale 20 km): teker kalkması 0, en düşük toplam yük ağırlığın %87-95'i. AE 5 km'den başlayan sürüşteki tek teker kalkmaları 7,5-7,9 km şehir içi kavşak virajlarında test botunun savrulmasından (yuvarlanma 8 rad/s), yüzeyden değil.
- `VehicleWheel.SmoothGround`: `EnvelopeSeconds` 0,25 → 0,1, `EnvelopeMax` 16 → 8 (200 km/s'de 28 → 11 m); ölçümler bu ayarla.
- Görüntüler (km 7,6 / 15 / 40 / 71,6 / 89,3 Sakarya köprüsü / 121,9 / 200 / 224,4 Eskişehir girişi): asfalt dokusu, çizgiler, refüj, bariyer, bozkır, şehir, portal levha, Porsuk; probe kamerası için `RouteCulling` kapatılmalı (oyun kamerasının çevresini çiziyor).
- Açık: modelde artık kendi levhaları var (`Signs`, uzaklık/hız/yön/portal); oyun da `RouteSigns` ile km taşı, hız, uzaklık ve çıkış levhası koyuyor - bazı yerlerde çift levha olabilir, hız sınırları farklı olabilir (model 70/110/90). Karar kullanıcıda. Kırıkkale'de çevre (Kızılırmak, Mamak, uzak arazi silueti) rapora göre yapılmadı.

## Görsel: ışık ve renk turu; insan/bulut/bina/ağaç istemleri (2026-10-13; derlendi + batch play-mode, oyun kamerasından 11:00 ve 19:12 kareleri önce/sonra; oyunda bakılmadı)

- Teşhis (oyun kamerası kareleri): stil tutarsızlığı (dokulu gerçekçi yol + düz renk kutu bina, topak ağaç, pamuk bulut), yüzsüz basit insanlar, düşük kontrast, gölgeler 50 m'de bitiyor, ortam gölgelemesi zayıf, gündüz kabin yalnız ortam ışığı. Kullanıcı yönü: "gerçekçi ile stilize arası".
- `GraphicsQuality`: gölge mesafesi Düşük/Orta/Yüksek 40/80/120 m (önce 30/40/50), kaskat 1/2/4 (4'lü bölme 0,035/0,125/0,375 → 4/15/45/120 m), SSAO artık Orta'da da açık; ayarları kodla (iç `m_Settings` alanları yansımayla): Yüksek yoğunluk 0,85, yarıçap 0,45, doğrudan ışık 0,15, AfterOpaque kapalı (yalnız ortam ışığına), tam çözünürlük; Orta 0,7 / 0,35 / yarım çözünürlük. Editörde play bitince asıl değerler geri konur (kaskat bölmeleri ve SSAO ayarları dahil).
- `WorldEnvironment.Grade` (çalışma anı profil kopyasında): kontrast 16, doygunluk 12, pozlama +0,25, gölgeler hafif soğuk / parlaklar hafif sıcak (ShadowsMidtonesHighlights), beyaz dengesi +5, vinyet 0,2.
- `BusExteriorLights`: gündüz kabin lambaları soğuk beyaz dolgu (`daylightFill` 0,3 × gün ışığı, lambalar yandıkça söner; sürücü gözüne 2,5-4,5 m'den yakın lambada yok - göstergede ve ön camda parlama yapıyordu).
- İstemler: `muavin-sim-assets/PROMPTS_2026-10-13_insanlar_ve_stil.md` - ortak sanat yönü paragrafı + 1) HumanRigged v2 (armatür/21 kemik/11 animasyon/16 parça/materyal adları aynı, boyanan materyallerin dokusu renksiz açık gri, ≤ 22k üçgen, omuz ≤ 0,54 m), 2) Clouds.glb (gerçek metre, 12 bulut, tek "Cloud" materyali), 3) Bld_*.glb (ayak izi/yükseklik aynı, `Bld_Plaster` renksiz, her cam ayrı `Bld_Window*`/`Bld_Shop*`), 4) rota ağaçları (şablon adları, _B çeşidi, vertex R = rüzgâr ağırlığı).
- Önce/sonra kareleri: scratchpad `look/` (prob `LookProbe.cs.txt`: host, menü gizli, güneşli, saat dondurulur, 11:00 ve 19:2 kokpit/kabin/otobüs/otogar, 30 km'de yol; `RouteCulling` kapatılmalı).

## Yeni modeller: insan v2, bulutlar, 10 bina, rota ağaçları (2026-10-13; batch sahne kurulumu + play-mode entegrasyon kaydı ve kareler; oyunda bakılmadı)

- Kaynak: `muavin-sim-assets/RAPOR_2026-10-13_modeller.md`. Eski glb'ler: `%LOCALAPPDATA%\Temp\claude\old_models_before_2026-10-13\`. Kopyalanan: `people/HumanRigged.glb`, `environment/Clouds.glb`, `environment/buildings/Bld_*.glb` (10), `environment/AnkaraEskisehir/*_P*_Road.glb/json`; `PlayerSceneSetup.SetupPlayer` batch'te çalıştı.
- İnsan: rigli model zaten 1,75 m (eski ve yeni aynı; oyun rigliyi ölçeklemiyor - "2,05 m" eski rigsiz Human.glb içindi, prompt yanlış yazmıştı). Yüzlü, 18 574 üçgen, 16 doku. Rapordaki eksikler: oturunca etek büzüşüyor, başörtüsü/yelekte cm düzeyinde içe geçme, ceket 0,557 m.
- Binalar: modeller duvarı `Bld_Plaster` adıyla getirdi (promptumdaki hata; oyunun model adı `Bld_Wall`). `RouteBuildings` artık ikisini de boyar/değiştirir (`StandIn`, `Tint`): Eskişehir'de 9641 duvar diliminin 9101'i boyalı. Yeni malzemeler `Bld_Solar`, `Bld_Dome` kendi glTF malzemeleriyle.
- Ağaçlar: yapraklar alfa kesik kart, rüzgâr ağırlığı vertex R. `MuavinSim/Foliage` genişletildi: `_BaseMap` + `_Cutoff` (`_ALPHATEST_ON`, gölge/derinlik geçişlerinde de kesiyor), `_WIND_RED` (ağırlık = renk R, renk albedo değil). `RouteSurfaces.Resolve`: kaynağında doku olan malzeme foliage'a giderken o dokulu kopya (renk 0,95, salınım 0,2 m hepsinde aynı, MASK ise alfa kesme + iki yüz); `Swap.texturedOnly` (yeni `Foliage_Bark`, Env_Bark yalnız dokuluysa - Kırıkkale'nin eski gövdeleri olduğu gibi). Kayıt: Eskişehir'de Foliage_Leaves/Poplar/Pine (dokulu, `_ALPHATEST_ON,_WIND_RED`) ve Foliage_Bark (`_WIND_RED`); `RoutePropInstancer` takas sonrası malzemeleri alıyor. Kareler: yaprak kenarları kesik, opak kare yok.
- Görünüş sorunları (model tarafı): kavak üst üste yuvarlaklar, çam katlı diskler ve çok koyu; insan biraz manken gibi.

## Düzeltme turu modelleri (2026-10-13 akşam; batch sahne kurulumu + entegrasyon kaydı)

- Rapor: `muavin-sim-assets/RAPOR_2026-10-13_duzeltme.md`. Ağaçlar alındı (kavak gerçek kavak formunda, çam karaçam formunda ve %37 aydınlatılmış): AE P1-P4B glb/json kopyalandı, sahne kuruldu; foliage bağları aynı (dokulu, `_ALPHATEST_ON,_WIND_RED`).
- İnsan düzeltmesi ALINMADI: içe geçmeyi sıfırlamak için giysiler şişirilip köşeler birleştirilmiş - yelek omuzlarda sivri/buruşuk, ağız bulanık; ilk v2 daha iyi. Projede ilk v2 kalıyor (`muavin-sim-assets/people/HumanRigged_before_duzeltme_2026-10-13.glb` ile aynı).
