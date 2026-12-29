// SPDX-License-Identifier: GPL-2.0-or-later
// Standalone libsidplayfp 3.3.0 test oracle for DatabaseChecks.cs.
// Paths and fingerprint queries arrive over stdin. All files are opened read-only.
#include "utils/SidDatabase.h"
#include "sidplayfp/SidTune.h"
#include <cstdint>
#include <filesystem>
#include <iostream>
#include <sstream>
#include <string>
#include <vector>

int main()
{
    std::ios::sync_with_stdio(false);
    std::cin.tie(nullptr);
    SidDatabase db;
    std::string line;
    while (std::getline(std::cin, line))
    {
        std::istringstream query(line);
        char op;
        if (!(query >> op)) return 2;
        if (op == 'O')
        {
            std::string path;
            if (!std::getline(query >> std::ws, path)) return 2;
            std::cout << db.open(std::filesystem::u8path(path).c_str());
        }
        else if (op == 'C')
        {
            db.close();
            std::cout << 1;
        }
        else if (op == 'E')
            std::cout << db.error();
        else
        {
            unsigned song;
            std::string key;
            if (!(query >> song >> key)) return 2;
            if (op == 'M') std::cout << db.lengthMs(key.c_str(), song);
            else if (op == 'L') std::cout << db.length(key.c_str(), song);
            else if (op == 'T' || op == 'S' || op == 'H' || op == 't' || op == 's')
            {
                if (key.size() % 2 || key.size() > 2 * 66686) return 2;
                std::vector<uint8_t> file;
                for (std::size_t i = 0; i < key.size(); i += 2)
                    file.push_back(static_cast<uint8_t>(std::stoul(key.substr(i, 2), nullptr, 16)));
                SidTune tune(file.data(), static_cast<uint_least32_t>(file.size()));
                if (!tune.getStatus()) return 3;
                // Lower case requests retain the initial zero selection.
                if (op != 't' && op != 's') tune.selectSong(song);
                if (op == 'T' || op == 't') std::cout << db.lengthMs(tune);
                else if (op == 'S' || op == 's') std::cout << db.length(tune);
                else
                {
                    char oldKey[SidTune::MD5_LENGTH + 1], newKey[SidTune::MD5_LENGTH + 1];
                    std::cout << tune.createMD5(oldKey) << ' ' << tune.createMD5New(newKey);
                }
            }
            else return 2;
        }
        std::cout << '\n';
    }
}
