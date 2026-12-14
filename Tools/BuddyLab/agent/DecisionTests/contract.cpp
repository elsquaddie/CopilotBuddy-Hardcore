#include "../../server/training/DecisionContract.h"
#include <iostream>
#include <sstream>
#include <string>

int main()
{
    std::string line;
    int tested = 0;
    while (std::getline(std::cin, line))
    {
        if (line.empty() || line[0] == '#') continue;
        double age;
        bool same, connected, stopped, blocked, visible, sent, accepted, confirmed;
        int failure;
        std::string expected, outcome;
        std::istringstream row(line);
        if (!(row >> age >> same >> connected >> stopped >> blocked >> visible
                  >> sent >> accepted >> confirmed >> failure >> expected >> outcome)) return 2;
        auto gate = DecisionV2::Gate(age, same, connected, stopped, blocked, visible);
        auto result = DecisionV2::Resolve(gate, sent, accepted, confirmed, DecisionV2::Failure(failure));
        if (gate != expected || result != outcome)
        {
            std::cerr << line << ": " << gate << ' ' << result << '\n';
            return 1;
        }
        ++tested;
    }
    std::cout << "C++ v" << DecisionV2::Schema << " cases=" << tested << '\n';
    return tested < 16 ? 2 : 0;
}
