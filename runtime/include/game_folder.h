#pragma once

#include <cstdint>
#include <filesystem>
#include <optional>
#include <string>
#include <string_view>

// The player's own copy of New Super Mario Bros. Wii, extracted with Dolphin ("Extract Entire Disc"):
// a folder holding files/ and sys/. This port runs only the USA disc, revision 1 (SMNE01 rev 1);
// other revisions place the game's code elsewhere.
namespace GameFolder {

// The extracted game at `path` (or its DATA subfolder); empty when there is none.
std::filesystem::path Find(const std::filesystem::path& path);

// Why the game at `root` can't be used ("" when it can): not an extracted disc, another game or
// revision (read from sys/boot.bin), or files left out ("The folder doesn't include all required
// files.": any file its sys/fst.bin lists that isn't there, or sys/boot.bin, main.dol, fst.bin).
std::string Problem(const std::filesystem::path& root);

// What a disc is to this build, from its ID and revision (boot.bin bytes 0-5 and 7).
enum class Disc { Supported, NeedsSupportModule, Unsupported };
Disc Identify(std::string_view id, int revision);

// A support module lets this build run a disc it wasn't translated from (the PAL disc, SMNP01
// revision 1, for the base game). Not built yet: For() finds none, so such a disc gets the same
// "That is SMNP01, not ..." answer as any other.
namespace SupportModule {
struct Offer {
    std::string message;         // what the player is told
    uint64_t downloadBytes = 0;  // 0 when there's nothing to download
};
std::optional<Offer> For(std::string_view id, int revision);
} // namespace SupportModule

// At startup, before anything reads the disc. Windows and Linux: the game is asked for when it is
// missing or wrong (Open Disc Image, which is read in place, or Open Extracted Disc Folder), and
// saved to Config.toml. A "game" folder next to the program ("game-newer" for Newer) is picked up by
// itself, and so is one disc image next to it. Files left out are also said in a message box.
// Switch has no chooser: the shared extracted base game in discs/SMNE01 next to the launcher, then
// [paths] dvd_root when it names an extracted folder. Images are not read on Switch.
// Returns false when the player gave up (the program then quits), or when Switch found nothing at
// all, in which case StartupProblem() says what to do and main.cpp shows it before the boot.
bool EnsureConfigured();

// Why Switch found no game, in words for the player (the launcher folder, discs/SMNE01, and the
// extracted-folder fallback in [paths] dvd_root); empty on every other platform and whenever
// EnsureConfigured() succeeded.
const std::string& StartupProblem();

// The first line of the applet for StartupProblem(): "missing" when nothing was found at all, "can't
// be used" when a folder or image is there and was rejected.
const char* StartupProblemTitle();

// Whether the game being played is the original: a retail disc ID (SMNE01, SMNP01), read from
// sys/boot.bin. A modded disc with its own ID (Newer and the like) isn't. The disc's main.dol isn't
// asked (game_folder.cpp says why). Worked out once, at the first call (main.cpp makes it at startup,
// once the folder is known).
bool RetailDisc();

} // namespace GameFolder
