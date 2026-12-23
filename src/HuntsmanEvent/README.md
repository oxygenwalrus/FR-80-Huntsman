# Solstice 0.8.0

Optional single-player add-on for the FR-80 Huntsman in Nuclear Option (tested with the game update of 21 December 2026 and Blueprinter 2.2.0). Extract the BepInEx folder into the game directory and let it replace the old HuntsmanEvent.dll. Remove only BepInEx/plugins/HuntsmanEvent.dll to uninstall. Keep the add-on installed while using saved loadouts that include Solstice.

Enable event content in the mission settings and look in Whole Bay for Solstice (1 Mt).

New in 0.8.0: its own stats.

- Price 95 million per bomb (the game's 250 kt bomb: 28), charged and refunded like any weapon.
- Radar signature 0.0008 (250 kt bomb: 0.2), so a radar sees the falling bomb at about a quarter of the distance. In the bay it adds nothing to the aircraft's signature. Visible from 1,500 m instead of 4,000 m.
- Mass 1,100 kg instead of 400 kg. Fin area is scaled alike, so it falls, glides and steers like the 250 kt bomb.
- Each bomb takes one warhead from the airbase's nuclear stockpile, the same way the game's own nuclear bombs do. It is not offered when the stockpile is empty or before the mission allows strategic weapons, and an unused bomb goes back to the stockpile. The game keeps one stockpile for tactical and strategic warheads.
- Fuse as before: arms 16 seconds after release and detonates below 500 m (1650 ft). The blast reaches about 13 km.

Also in 0.8.0: its own loadout icon and description, a stem that stays joined to the ground and the cap, and a white column of spray with a ring of mist when it detonates over water.

Since 0.7.0: a new model. A smooth low-visibility body with a sharp edge along each side, saw-tooth joints, a gold-tinted seeker window under the nose, and four fins that stay hidden in slots in the bay and slide out after release. New paint with relief and gloss.

The detonation is new as well: a double flash, warm light on the ground, a cap that keeps growing to several kilometres and glows for about a minute, fire drawn up into it, a thicker stem and a wide brown dust cloud. This is appearance only: yield, blast damage and audio are those of 0.6.0, and the game's own bombs keep their effects and stats. Views/Detonation.jpg compares 0.6.0 (left) and 0.8.0 (right) in the game.

Avoid multiplayer: the add-on adds network definitions at runtime, and different plugin sets may assign different indices.

For developers: model.py writes the shape (numpy), paint.py the three paint sheets (numpy, scipy, Pillow, Windows fonts), icon.py the loadout icon. Build with dotnet build -c Release; override the game path with -p:Game="...". Start the game with -solsticeCheck to log a check of registration, event filtering, stats, model, cloud and stock isolation.
