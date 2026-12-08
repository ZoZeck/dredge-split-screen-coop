using System;
using System.Collections.Generic;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Every text the mod shows to players, in all languages DREDGE supports. Pure data, no Unity:
    /// unit tests check that each key has every language and the same {0}/{1} placeholders.
    /// The game's locale code is mapped to one of <see cref="Languages"/> by <see cref="LanguageOf"/>;
    /// an unknown language falls back to English.
    /// </summary>
    internal static class CoopTexts
    {
        /// <summary>Column order of every entry in <see cref="Table"/>.</summary>
        public static readonly string[] Languages = { "en", "ru", "de", "fr", "it", "es", "pt", "pl", "ja", "ko", "zh-Hans", "zh-Hant" };

        public const string MenuCoop = "dss.menu.coop";
        public const string WhoText = "dss.who.text";
        public const string WhoBoth = "dss.who.both";
        public const string WhoSolo1 = "dss.who.solo1";
        public const string WhoSolo2 = "dss.who.solo2";
        public const string QuitNotBoth = "dss.quit.notboth";
        public const string QuitNoSave = "dss.quit.nosave";
        public const string CopyButton = "dss.copy.button";
        public const string CopyPick = "dss.copy.pick";
        public const string CopyBoat = "dss.copy.boat";
        public const string CopyBoatCopy = "dss.copy.boat.copy";
        public const string CopyBoatNew = "dss.copy.boat.new";
        public const string CopyDay = "dss.copy.day";
        public const string ReportBug = "coop.report-bug";
        public const string Ok = "coop.ok";
        public const string VersionBlocked = "dss.version.blocked";
        public const string BannerSaved = "dss.banner.saved";
        public const string BannerDock = "dss.banner.dock";
        public const string AtSeaBoth = "dss.atsea.both";
        public const string AtSeaP1 = "dss.atsea.p1";
        public const string AtSeaP2 = "dss.atsea.p2";
        public const string AtSeaNone = "dss.atsea.none";
        public const string SleepNeedDock = "dss.sleep.needdock";
        public const string SleepPartnerDock = "dss.sleep.partnerdock";
        public const string SleepWait = "dss.sleep.wait";
        public const string SleepPartnerRest = "dss.sleep.partnerrest";
        public const string PadConnect = "dss.pad.connect";

        /// <summary>Game locale code ("en", "pt-BR", "ja-JP", "zh-Hant"…) → one of <see cref="Languages"/>.</summary>
        public static string LanguageOf(string localeCode)
        {
            string c = (localeCode ?? "").Trim().ToLowerInvariant();
            if (c.StartsWith("zh"))
                return c.Contains("hant") || c.Contains("tw") || c.Contains("hk") || c.Contains("mo") ? "zh-Hant" : "zh-Hans";
            foreach (var l in Languages)
                if (l.Length == 2 && (c == l || c.StartsWith(l + "-") || c.StartsWith(l + "_"))) return l;
            return "en";
        }

        /// <summary>Text of a key in a language; missing language → English; unknown key → the key itself.</summary>
        public static string Get(string key, string language)
        {
            if (!Table.TryGetValue(key, out var row)) return key;
            int i = Array.IndexOf(Languages, language);
            return i >= 0 && !string.IsNullOrEmpty(row[i]) ? row[i] : row[0];
        }

        public static IEnumerable<string> Keys => Table.Keys;
        public static string[] Row(string key) => Table[key];

        // Columns: en, ru, de, fr, it, es, pt (Brazil), pl, ja, ko, zh-Hans, zh-Hant.
        private static readonly Dictionary<string, string[]> Table = new Dictionary<string, string[]>
        {
            { MenuCoop, new[] {
                "Co-op (2 players)", "Кооп (2 игрока)", "Koop (2 Spieler)", "Coop (2 joueurs)", "Coop (2 giocatori)",
                "Coop (2 jugadores)", "Coop (2 jogadores)", "Kooperacja (2 graczy)", "協力プレイ（2人）", "협동 (2인)",
                "合作（2人）", "合作（2人）" } },
            { WhoText, new[] {
                "Who is playing today?\n\n“Together” — each on their own boat, split screen.\n“Solo” — one boat full screen; the other waits at its dock with all its cargo.",
                "Кто сегодня играет?\n\n«Вдвоём» — каждый на своей лодке, экран делится пополам.\n«Один» — одна лодка на весь экран; вторая ждёт у своего причала со всем грузом.",
                "Wer spielt heute?\n\n„Zusammen“ — jeder auf seinem eigenen Boot, geteilter Bildschirm.\n„Allein“ — ein Boot im Vollbild; das andere wartet mit seiner ganzen Ladung an seinem Anleger.",
                "Qui joue aujourd’hui ?\n\n« Ensemble » — chacun sur son bateau, écran partagé.\n« Seul » — un seul bateau en plein écran ; l’autre attend à son quai avec toute sa cargaison.",
                "Chi gioca oggi?\n\n«Insieme»: ognuno sulla propria barca, schermo condiviso.\n«Da solo»: una barca a schermo intero; l’altra aspetta al suo molo con tutto il carico.",
                "¿Quién juega hoy?\n\n«Juntos»: cada uno en su barco, pantalla dividida.\n«Solo»: un barco a pantalla completa; el otro espera en su muelle con toda su carga.",
                "Quem vai jogar hoje?\n\n“Juntos”: cada um no seu barco, tela dividida.\n“Sozinho”: um barco em tela cheia; o outro espera no seu cais com toda a carga.",
                "Kto dziś gra?\n\n„Razem” — każdy na swojej łodzi, podzielony ekran.\n„Solo” — jedna łódź na cały ekran; druga czeka w swoim porcie z całym ładunkiem.",
                "今日は誰が遊びますか？\n\n「2人で」— それぞれ自分の船に乗り、画面を分割します。\n「1人で」— 1隻の船を全画面で操作します。もう1隻は積荷を載せたまま自分の港で待ちます。",
                "오늘은 누가 플레이하나요?\n\n\"함께\" — 각자 자기 배를 타고 화면을 나눕니다.\n\"혼자\" — 배 한 척을 전체 화면으로 플레이합니다. 다른 배는 화물을 실은 채 자기 부두에서 기다립니다.",
                "今天谁来玩？\n\n“一起”——各自驾驶自己的船，分屏游玩。\n“单人”——一艘船全屏游玩；另一艘船载着全部货物在自己的码头等待。",
                "今天誰來玩？\n\n「一起」——各自駕駛自己的船，分割畫面遊玩。\n「單人」——一艘船全螢幕遊玩；另一艘船載著全部貨物在自己的碼頭等待。" } },
            { WhoBoth, new[] {
                "Together", "Вдвоём", "Zusammen", "Ensemble", "Insieme", "Juntos", "Juntos", "Razem", "2人で", "함께", "一起", "一起" } },
            { WhoSolo1, new[] {
                "Solo: boat 1", "Один: лодка 1", "Allein: Boot 1", "Seul : bateau 1", "Da solo: barca 1", "Solo: barco 1",
                "Sozinho: barco 1", "Solo: łódź 1", "1人で：船1", "혼자: 배 1", "单人：船 1", "單人：船 1" } },
            { WhoSolo2, new[] {
                "Solo: boat 2", "Один: лодка 2", "Allein: Boot 2", "Seul : bateau 2", "Da solo: barca 2", "Solo: barco 2",
                "Sozinho: barco 2", "Solo: łódź 2", "1人で：船2", "혼자: 배 2", "单人：船 2", "單人：船 2" } },
            { QuitNotBoth, new[] {
                "Are you sure you want to quit?\n\nThe game saves only when both boats are docked.\n{0}. Last save: {1}.\nEverything since then will be lost.",
                "Вы действительно хотите выйти?\n\nИгра сохраняется, только когда обе лодки у причала.\n{0}. Последнее сохранение: {1}.\nВсё, что было после, пропадёт.",
                "Möchtest du wirklich beenden?\n\nDas Spiel speichert nur, wenn beide Boote angelegt haben.\n{0}. Letzter Speicherstand: {1}.\nAlles danach geht verloren.",
                "Voulez-vous vraiment quitter ?\n\nLa partie n’est sauvegardée que lorsque les deux bateaux sont à quai.\n{0}. Dernière sauvegarde : {1}.\nTout ce qui s’est passé depuis sera perdu.",
                "Vuoi davvero uscire?\n\nIl gioco salva solo quando entrambe le barche sono attraccate.\n{0}. Ultimo salvataggio: {1}.\nTutto ciò che è successo dopo andrà perso.",
                "¿Seguro que quieres salir?\n\nLa partida solo se guarda cuando los dos barcos están atracados.\n{0}. Último guardado: {1}.\nSe perderá todo lo que haya pasado desde entonces.",
                "Tem certeza de que quer sair?\n\nO jogo só salva quando os dois barcos estão atracados.\n{0}. Último salvamento: {1}.\nTudo o que aconteceu depois será perdido.",
                "Czy na pewno chcesz wyjść?\n\nGra zapisuje się tylko wtedy, gdy obie łodzie są zacumowane.\n{0}. Ostatni zapis: {1}.\nWszystko, co wydarzyło się później, przepadnie.",
                "本当に終了しますか？\n\nゲームは両方の船が停泊しているときだけセーブされます。\n{0}。最後のセーブ：{1}。\nそれ以降の進行は失われます。",
                "정말 종료하시겠습니까?\n\n두 배가 모두 정박해 있을 때만 게임이 저장됩니다.\n{0}. 마지막 저장: {1}.\n그 이후의 진행은 사라집니다.",
                "确定要退出吗？\n\n只有两艘船都停靠在码头时，游戏才会保存。\n{0}。上次保存：{1}。\n此后的所有进度都将丢失。",
                "確定要退出嗎？\n\n只有兩艘船都停靠在碼頭時，遊戲才會存檔。\n{0}。上次存檔：{1}。\n此後的所有進度都將遺失。" } },
            { QuitNoSave, new[] {
                "Quit without saving", "Выйти без сохранения", "Beenden ohne Speichern", "Quitter sans sauvegarder",
                "Esci senza salvare", "Salir sin guardar", "Sair sem salvar", "Wyjdź bez zapisywania", "セーブせずに終了",
                "저장하지 않고 종료", "不保存并退出", "不存檔並退出" } },
            { CopyButton, new[] {
                "From single",
                "Из одиночной",
                "Aus Solo",
                "Du solo",
                "Da singola",
                "Desde solo",
                "Do solo",
                "Z gry solo",
                "シングルから",
                "싱글에서",
                "从单人存档",
                "從單人存檔" } },
            { CopyPick, new[] {
                "Continue a single-player game together\n\nPick a single-player save. A copy goes into this co-op slot; the save itself is not changed.",
                "Продолжить одиночную игру вдвоём\n\nВыберите одиночное сохранение. В кооп-слот попадёт его копия, само сохранение не изменится.",
                "Ein Einzelspiel zu zweit fortsetzen\n\nWähle einen Einzelspieler-Speicherstand. Eine Kopie kommt in diesen Koop-Platz; der Speicherstand selbst bleibt unverändert.",
                "Continuer une partie solo à deux\n\nChoisissez une sauvegarde solo. Une copie est placée dans cet emplacement coop ; la sauvegarde elle-même n’est pas modifiée.",
                "Continua in due una partita singola\n\nScegli un salvataggio della partita singola. Una copia andrà in questo slot coop; il salvataggio originale non verrà modificato.",
                "Continuar una partida individual en compañía\n\nElige una partida guardada individual. Se copiará en esta ranura cooperativa; la partida original no cambia.",
                "Continuar um jogo solo a dois\n\nEscolha um salvamento solo. Uma cópia vai para este espaço coop; o salvamento original não é alterado.",
                "Kontynuuj grę solo we dwoje\n\nWybierz zapis gry solo. Jego kopia trafi do tego miejsca kooperacji; sam zapis się nie zmieni.",
                "シングルプレイを2人で続ける\n\nシングルプレイのセーブを選んでください。そのコピーがこの協力プレイのスロットに入ります。元のセーブは変更されません。",
                "싱글 플레이 게임을 둘이서 계속하기\n\n싱글 플레이 저장 파일을 선택하세요. 사본이 이 협동 슬롯에 들어가며 원본 저장 파일은 바뀌지 않습니다.",
                "两人继续单人游戏\n\n选择一个单人存档。它的副本会放入这个合作存档位，原存档不会改变。",
                "兩人繼續單人遊戲\n\n選擇一個單人存檔。它的副本會放入這個合作存檔位，原存檔不會改變。" } },
            { CopyBoat, new[] {
                "Boat of player 2\n\n“Copy of boat 1” — same hull, upgrades and equipment. Empty hold and trawl, no story items or relics. Can go anywhere right away.\n\n“New boat” — as at the start of the game: basic hull and starting equipment. Upgrades are bought again at the shipwright with shared money.\n\nBoat 2 appears at the same dock, in the next berth.",
                "Лодка второго игрока\n\n«Копия лодки 1» — тот же корпус, улучшения и снаряжение. Трюм и трал пустые, сюжетных предметов и реликвий нет. Можно сразу плыть куда угодно.\n\n«Новая лодка» — как в начале игры: простой корпус и стартовое снаряжение. Улучшения покупаются заново у корабельщика за общие деньги.\n\nЛодка 2 появится у того же причала, на соседнем месте.",
                "Boot von Spieler 2\n\n„Kopie von Boot 1“ — gleicher Rumpf, gleiche Verbesserungen und Ausrüstung. Laderaum und Schleppnetz sind leer, keine Story-Gegenstände oder Relikte. Kann sofort überallhin fahren.\n\n„Neues Boot“ — wie zu Spielbeginn: einfacher Rumpf und Startausrüstung. Verbesserungen werden beim Schiffbauer erneut mit dem gemeinsamen Geld gekauft.\n\nBoot 2 erscheint am selben Anleger, am nächsten Liegeplatz.",
                "Bateau du joueur 2\n\n« Copie du bateau 1 » — même coque, mêmes améliorations et équipement. Cale et chalut vides, sans objets d’histoire ni reliques. Peut aller partout tout de suite.\n\n« Nouveau bateau » — comme au début du jeu : coque de base et équipement de départ. Les améliorations se rachètent chez le constructeur naval avec l’argent commun.\n\nLe bateau 2 apparaît au même quai, à l’amarrage voisin.",
                "Barca del giocatore 2\n\n«Copia della barca 1»: stesso scafo, potenziamenti ed equipaggiamento. Stiva e rete a strascico vuote, nessun oggetto della storia né reliquia. Può andare subito ovunque.\n\n«Nuova barca»: come all’inizio del gioco, scafo base ed equipaggiamento iniziale. I potenziamenti si ricomprano dal carpentiere navale con il denaro comune.\n\nLa barca 2 compare allo stesso molo, nell’ormeggio accanto.",
                "Barco del jugador 2\n\n«Copia del barco 1»: mismo casco, mejoras y equipo. Bodega y red de arrastre vacías, sin objetos de la historia ni reliquias. Puede ir a cualquier parte desde el principio.\n\n«Barco nuevo»: como al empezar el juego, casco básico y equipo inicial. Las mejoras se vuelven a comprar en el astillero con el dinero común.\n\nEl barco 2 aparece en el mismo muelle, en el amarre de al lado.",
                "Barco do jogador 2\n\n“Cópia do barco 1”: mesmo casco, melhorias e equipamento. Porão e rede de arrasto vazios, sem itens da história nem relíquias. Pode ir a qualquer lugar logo de cara.\n\n“Barco novo”: como no início do jogo, casco básico e equipamento inicial. As melhorias são compradas de novo no estaleiro com o dinheiro compartilhado.\n\nO barco 2 aparece no mesmo cais, na vaga ao lado.",
                "Łódź gracza 2\n\n„Kopia łodzi 1” — ten sam kadłub, ulepszenia i wyposażenie. Pusta ładownia i włok, bez przedmiotów fabularnych i reliktów. Może od razu płynąć dokądkolwiek.\n\n„Nowa łódź” — jak na początku gry: podstawowy kadłub i startowe wyposażenie. Ulepszenia kupuje się od nowa u szkutnika za wspólne pieniądze.\n\nŁódź 2 pojawi się w tym samym porcie, na sąsiednim miejscu.",
                "プレイヤー2の船\n\n「船1のコピー」— 船体、アップグレード、装備は同じです。船倉とトロール網は空で、ストーリーアイテムや遺物はありません。すぐにどこへでも行けます。\n\n「新しい船」— ゲーム開始時と同じ、基本の船体と初期装備です。アップグレードは共有のお金で造船所であらためて購入します。\n\n船2は同じ港の隣の停泊所に現れます。",
                "플레이어 2의 배\n\n\"배 1 복사본\" — 선체, 업그레이드, 장비가 같습니다. 화물칸과 트롤망은 비어 있고 스토리 아이템과 유물은 없습니다. 바로 어디든 갈 수 있습니다.\n\n\"새 배\" — 게임을 처음 시작할 때처럼 기본 선체와 초기 장비입니다. 업그레이드는 공동 자금으로 조선소에서 다시 구매합니다.\n\n배 2는 같은 부두의 옆 정박 자리에 나타납니다.",
                "玩家 2 的船\n\n“船 1 的副本”——船体、升级和装备都相同。货舱和拖网是空的，没有剧情物品和遗物。可以立刻去任何地方。\n\n“新船”——和游戏开始时一样：基础船体和初始装备。升级需要用共同的钱在造船厂重新购买。\n\n船 2 会出现在同一个码头的相邻泊位。",
                "玩家 2 的船\n\n「船 1 的副本」——船體、升級和裝備都相同。貨艙和拖網是空的，沒有劇情物品和遺物。可以立刻去任何地方。\n\n「新船」——和遊戲開始時一樣：基礎船體和初始裝備。升級需要用共同的錢在造船廠重新購買。\n\n船 2 會出現在同一個碼頭的相鄰泊位。" } },
            { CopyBoatCopy, new[] {
                "Copy of boat 1", "Копия лодки 1", "Kopie von Boot 1", "Copie du bateau 1", "Copia della barca 1", "Copia del barco 1",
                "Cópia do barco 1", "Kopia łodzi 1", "船1のコピー", "배 1 복사본", "船 1 的副本", "船 1 的副本" } },
            { CopyBoatNew, new[] {
                "New boat", "Новая лодка", "Neues Boot", "Nouveau bateau", "Nuova barca", "Barco nuevo", "Barco novo", "Nowa łódź",
                "新しい船", "새 배", "新船", "新船" } },
            { CopyDay, new[] {
                "{0} — day {1}", "{0} — день {1}", "{0} — Tag {1}", "{0} — jour {1}", "{0} — giorno {1}", "{0} — día {1}",
                "{0} — dia {1}", "{0} — dzień {1}", "{0} — {1}日目", "{0} — {1}일째", "{0} — 第 {1} 天", "{0} — 第 {1} 天" } },
            { ReportBug, new[] {
                "Report a bug", "Сообщить об ошибке", "Fehler melden", "Signaler un bug", "Segnala un bug", "Informar de un error",
                "Relatar um erro", "Zgłoś błąd", "バグを報告", "버그 신고", "报告错误", "回報錯誤" } },
            { Ok, new[] {
                "OK", "Понятно", "OK", "OK", "OK", "Entendido", "Entendi", "OK", "OK", "확인", "知道了", "知道了" } },
            { VersionBlocked, new[] {
                "Co-op is disabled\n\nThe mod was tested on DREDGE {0}, but you have version {1}. So that the game update can't damage your co-op saves, co-op will be back once the mod is updated.\n\nSingle-player works as usual.",
                "Кооп выключен\n\nМод проверен на DREDGE {0}, а у вас версия {1}. Чтобы обновление игры не испортило кооп-сохранения, кооп включится после обновления мода.\n\nОдиночная игра работает как обычно.",
                "Koop ist deaktiviert\n\nDie Mod wurde mit DREDGE {0} getestet, du hast Version {1}. Damit das Spiel-Update deine Koop-Speicherstände nicht beschädigt, ist der Koop erst nach einem Update der Mod wieder verfügbar.\n\nDas Einzelspiel funktioniert wie gewohnt.",
                "Coop désactivée\n\nLe mod a été testé avec DREDGE {0}, mais vous avez la version {1}. Pour que la mise à jour du jeu n’abîme pas vos sauvegardes coop, la coop reviendra quand le mod sera mis à jour.\n\nLe jeu solo fonctionne normalement.",
                "Coop disattivata\n\nLa mod è stata testata su DREDGE {0}, ma tu hai la versione {1}. Perché l’aggiornamento del gioco non danneggi i salvataggi coop, la coop tornerà quando la mod sarà aggiornata.\n\nLa partita singola funziona come sempre.",
                "Cooperativo desactivado\n\nEl mod se probó en DREDGE {0}, pero tienes la versión {1}. Para que la actualización del juego no dañe tus partidas cooperativas, el cooperativo volverá cuando se actualice el mod.\n\nEl modo individual funciona como siempre.",
                "Coop desativado\n\nO mod foi testado no DREDGE {0}, mas você tem a versão {1}. Para que a atualização do jogo não estrague seus salvamentos coop, o coop voltará quando o mod for atualizado.\n\nO modo solo funciona normalmente.",
                "Kooperacja wyłączona\n\nMod był testowany na DREDGE {0}, a ty masz wersję {1}. Aby aktualizacja gry nie uszkodziła zapisów kooperacji, kooperacja wróci po aktualizacji moda.\n\nGra solo działa normalnie.",
                "協力プレイは無効です\n\nこのMODはDREDGE {0}で動作確認されていますが、お使いのバージョンは{1}です。ゲームのアップデートで協力プレイのセーブが壊れないよう、MODが更新されるまで協力プレイは使えません。\n\nシングルプレイは通常どおり遊べます。",
                "협동 플레이가 꺼져 있습니다\n\n이 모드는 DREDGE {0}에서 테스트되었지만 현재 버전은 {1}입니다. 게임 업데이트로 협동 저장 파일이 손상되지 않도록 모드가 업데이트될 때까지 협동 플레이를 사용할 수 없습니다.\n\n싱글 플레이는 평소처럼 작동합니다.",
                "合作模式已关闭\n\n本模组在 DREDGE {0} 上测试，而你的版本是 {1}。为避免游戏更新损坏合作存档，合作模式将在模组更新后恢复。\n\n单人游戏照常运行。",
                "合作模式已關閉\n\n本模組在 DREDGE {0} 上測試，而你的版本是 {1}。為避免遊戲更新損壞合作存檔，合作模式將在模組更新後恢復。\n\n單人遊戲照常運行。" } },
            { BannerSaved, new[] {
                "Game saved", "Игра сохранена", "Spiel gespeichert", "Partie sauvegardée", "Partita salvata", "Partida guardada",
                "Jogo salvo", "Gra zapisana", "セーブしました", "게임이 저장되었습니다", "游戏已保存", "遊戲已存檔" } },
            { BannerDock, new[] {
                "To save, both players must dock", "Для сохранения оба игрока должны причалить", "Zum Speichern müssen beide Spieler anlegen",
                "Pour sauvegarder, les deux joueurs doivent accoster", "Per salvare, entrambi i giocatori devono attraccare",
                "Para guardar, los dos jugadores deben atracar", "Para salvar, os dois jogadores precisam atracar",
                "Aby zapisać grę, obaj gracze muszą zacumować", "セーブするには両方のプレイヤーが停泊する必要があります",
                "저장하려면 두 플레이어 모두 정박해야 합니다", "两名玩家都停靠码头后才能保存", "兩名玩家都停靠碼頭後才能存檔" } },
            { AtSeaBoth, new[] {
                "Both boats are at sea", "Обе лодки в море", "Beide Boote sind auf See", "Les deux bateaux sont en mer",
                "Entrambe le barche sono in mare", "Los dos barcos están en el mar", "Os dois barcos estão no mar",
                "Obie łodzie są na morzu", "両方の船が海上にいます", "두 배 모두 바다에 있습니다", "两艘船都在海上", "兩艘船都在海上" } },
            { AtSeaP1, new[] {
                "Boat 1 is at sea", "Лодка 1 в море", "Boot 1 ist auf See", "Le bateau 1 est en mer", "La barca 1 è in mare",
                "El barco 1 está en el mar", "O barco 1 está no mar", "Łódź 1 jest na morzu", "船1が海上にいます", "배 1이 바다에 있습니다",
                "船 1 在海上", "船 1 在海上" } },
            { AtSeaP2, new[] {
                "Boat 2 is at sea", "Лодка 2 в море", "Boot 2 ist auf See", "Le bateau 2 est en mer", "La barca 2 è in mare",
                "El barco 2 está en el mar", "O barco 2 está no mar", "Łódź 2 jest na morzu", "船2が海上にいます", "배 2가 바다에 있습니다",
                "船 2 在海上", "船 2 在海上" } },
            { AtSeaNone, new[] {
                "Both boats are docked", "Обе лодки у причала", "Beide Boote haben angelegt", "Les deux bateaux sont à quai",
                "Entrambe le barche sono attraccate", "Los dos barcos están atracados", "Os dois barcos estão atracados",
                "Obie łodzie są zacumowane", "両方の船が停泊しています", "두 배 모두 정박해 있습니다", "两艘船都已停靠", "兩艘船都已停靠" } },
            { SleepNeedDock, new[] {
                "The other player must dock too. Waiting. Hold B to cancel.",
                "Второй игрок тоже должен причалить. Ждём. Отмена — удерживайте B.",
                "Der andere Spieler muss auch anlegen. Warte. Abbrechen: B halten.",
                "L’autre joueur doit aussi accoster. En attente. Annuler : maintenez B.",
                "Anche l’altro giocatore deve attraccare. In attesa. Annulla: tieni premuto B.",
                "El otro jugador también debe atracar. Esperando. Cancelar: mantén B.",
                "O outro jogador também precisa atracar. Aguardando. Cancelar: segure B.",
                "Drugi gracz też musi zacumować. Czekamy. Anuluj: przytrzymaj B.",
                "もう1人も停泊する必要があります。待機中。Bを長押しでキャンセル。",
                "다른 플레이어도 정박해야 합니다. 대기 중. B를 길게 눌러 취소.",
                "另一名玩家也需停靠码头。等待中。按住 B 取消。",
                "另一名玩家也需停靠碼頭。等待中。按住 B 取消。" } },
            { SleepPartnerDock, new[] {
                "Your partner wants to sleep: dock anywhere and choose Rest.",
                "Напарник хочет спать: причальте и выберите отдых.",
                "Dein Partner will schlafen: Lege an und wähle Ausruhen.",
                "Votre partenaire veut dormir : accostez et choisissez Se reposer.",
                "Il tuo compagno vuole dormire: attracca e scegli Riposa.",
                "Tu compañero quiere dormir: atraca y elige Descansar.",
                "Seu parceiro quer dormir: atraque e escolha Descansar.",
                "Partner chce spać: zacumuj i wybierz odpoczynek.",
                "相棒が眠りたがっています。停泊して「休む」を選んでください。",
                "동료가 자고 싶어 합니다. 정박하고 휴식을 선택하세요.",
                "同伴想睡觉：请停靠并选择休息。",
                "同伴想睡覺：請停靠並選擇休息。" } },
            { SleepWait, new[] {
                "Waiting for the other player to choose Rest. Hold B to cancel.",
                "Ждём, пока второй игрок выберет отдых. Отмена — удерживайте B.",
                "Warte, bis der andere Spieler Ausruhen wählt. Abbrechen: B halten.",
                "En attente que l’autre joueur choisisse Se reposer. Annuler : maintenez B.",
                "In attesa che l’altro giocatore scelga Riposa. Annulla: tieni premuto B.",
                "Esperando a que el otro jugador elija Descansar. Cancelar: mantén B.",
                "Aguardando o outro jogador escolher Descansar. Cancelar: segure B.",
                "Czekamy, aż drugi gracz wybierze odpoczynek. Anuluj: przytrzymaj B.",
                "もう1人が「休む」を選ぶのを待っています。Bを長押しでキャンセル。",
                "다른 플레이어가 휴식을 선택하기를 기다리는 중. B를 길게 눌러 취소.",
                "等待另一名玩家选择休息。按住 B 取消。",
                "等待另一名玩家選擇休息。按住 B 取消。" } },
            { SleepPartnerRest, new[] {
                "Your partner wants to sleep: choose Rest at the dock.",
                "Напарник хочет спать: выберите отдых у причала.",
                "Dein Partner will schlafen: Wähle am Anleger Ausruhen.",
                "Votre partenaire veut dormir : choisissez Se reposer au quai.",
                "Il tuo compagno vuole dormire: scegli Riposa al molo.",
                "Tu compañero quiere dormir: elige Descansar en el muelle.",
                "Seu parceiro quer dormir: escolha Descansar no cais.",
                "Partner chce spać: wybierz odpoczynek w porcie.",
                "相棒が眠りたがっています。港で「休む」を選んでください。",
                "동료가 자고 싶어 합니다. 부두에서 휴식을 선택하세요.",
                "同伴想睡觉：请在码头选择休息。",
                "同伴想睡覺：請在碼頭選擇休息。" } },
            { PadConnect, new[] {
                "Connect a second gamepad — co-op will start by itself.",
                "Подключите второй геймпад — кооп начнётся сам.",
                "Schließe ein zweites Gamepad an — der Koop startet dann von selbst.",
                "Branchez une deuxième manette : la coop démarrera d’elle-même.",
                "Collega un secondo gamepad: la coop partirà da sola.",
                "Conecta un segundo mando: el cooperativo empezará solo.",
                "Conecte um segundo controle: o coop começará sozinho.",
                "Podłącz drugi pad — kooperacja uruchomi się sama.",
                "2台目のコントローラーを接続してください。協力プレイが自動で始まります。",
                "두 번째 게임패드를 연결하세요. 협동 플레이가 자동으로 시작됩니다.",
                "请连接第二个手柄，合作模式会自动开始。",
                "請連接第二個手把，合作模式會自動開始。" } },
        };
    }
}
