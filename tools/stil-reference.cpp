// SPDX-License-Identifier: GPL-2.0-or-later
// STILview oracle for tests/Checks/StilChecks.cs. SRC is libsidplayfp 3.3.0's src.
// g++ -std=c++17 -O2 -I"$SRC" tools/stil-reference.cpp "$SRC/.libs/libstilview.a" -o stil-reference
#include "utils/STILview/stil.h"
#include <cstdio>
#include <iostream>
#include <memory>
#include <string>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

// Each query returns the error, severity, diagnostic and a nullable byte string.
static void emit(const STIL& stil, const char* text)
{
    std::cout.put(char(stil.getError())).put(char(stil.hasCriticalError()));
    std::cout << stil.getErrorStr() << '\0';
    std::cout.put(char(text != nullptr));
    if (text) std::cout << text << '\0';
}

int main()
{
#ifdef _WIN32
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) return 1;
#endif
    std::cin.tie(nullptr);
    auto stil = std::make_unique<STIL>();
    char op;
    int tune, field;
    std::string path;
    while (std::cin >> op >> tune >> field)
    {
        if (std::cin.get() != ' ' || !std::getline(std::cin, path)) return 2;
        if (!path.empty() && path.back() == '\r') path.pop_back();
        if (field < STIL::all || field > STIL::comment) return 3;
        const auto which = static_cast<STIL::STILField>(field);
        const char* result = nullptr;
        char number[64];
        switch (op)
        {
            case 'N':
                stil = std::make_unique<STIL>("/metadata/list", "/metadata/bugs");
                break;
            case 'S': result = stil->setBaseDir(path.c_str()) ? "1" : "0"; break;
            case 'V': result = stil->getVersion(); break;
            case 'v':
            case 'f':
                std::snprintf(number, sizeof(number), "%.2f",
                              op == 'v' ? stil->getVersionNo() : stil->getSTILVersionNo());
                result = number;
                break;
            case 'E': result = stil->getEntry(path.c_str(), tune, which); break;
            case 'B': result = stil->getBug(path.c_str(), tune); break;
            case 'G': result = stil->getGlobalComment(path.c_str()); break;
            case 'e': result = stil->getAbsEntry(path.c_str(), tune, which); break;
            case 'b': result = stil->getAbsBug(path.c_str(), tune); break;
            case 'g': result = stil->getAbsGlobalComment(path.c_str()); break;
            default: return 4;
        }
        emit(*stil, result);
    }
    return std::cin.eof() && std::cout.flush() ? 0 : 5;
}
