namespace YxDrawPredict
{
    // Base IDs in card_pool.json order, matched against CardConfig. Only ordinary
    // initial cards belong here. Transforms share a slot, mutations do not seed one.
    public static class InitialPool
    {
        static readonly int[][] Groups = new int[][]
        {
            null,
            new int[] { // cloud-spirit
                1000001, 1000002, 1000003, 1000004, 1000005, 1000006, 1000007, 1000009, 1000010, 1000012, 1000021, 1000013,
                1000016, 1000015, 1000014, 1000018, 1000024, 1000019, 1000017, 1000033, 1000030, 1000011, 1000022, 1000088,
                1000026, 1000028, 1000027, 1000063, 1000031, 1000020, 1000023, 1000029, 1000008, 1000046, 1000032, 1000089,
                1000039, 1000040, 1000034, 1000065, 1000059, 1000036, 1000038, 1000037, 1000041, 1000035, 1000091, 1000090,
                1000042, 1000060, 1000043, 1000045, 1000044, 1000025, 1000064, 1000066, 1000098, 1000095, 1000092, 1000094,
            },
            new int[] { // heptastar
                4000023, 4000008, 4000011, 4000010, 4000003, 4000002, 4000001, 4000004, 4000005, 4000061, 4000006, 4000013,
                4000024, 4000028, 4000009, 4000016, 4000015, 4000030, 4000019, 4000020, 4000027, 4000021, 4000018, 4000090,
                4000032, 4000029, 4000025, 4000031, 4000068, 4000040, 4000022, 4000017, 4000042, 4000043, 4000033, 4000091,
                4000038, 4000039, 4000014, 4000034, 4000062, 4000035, 4000063, 4000037, 4000036, 4000059, 4000092, 4000093,
                4000045, 4000044, 4000026, 4000046, 4000041, 4000060, 4000066, 4000067, 4000097, 4000096, 4000094, 4000095,
            },
            new int[] { // five-element
                7000003, 7000004, 7000009, 7000010, 7000011, 7000013, 7000001, 7000002, 7000006, 7000007, 7000060, 7000018,
                7000017, 7000021, 7000022, 7000023, 7000024, 7000016, 7000015, 7000019, 7000037, 7000014, 7000094, 7000036,
                7000028, 7000031, 7000032, 7000012, 7000062, 7000025, 7000026, 7000029, 7000059, 7000067, 7000095, 7000061,
                7000027, 7000038, 7000039, 7000040, 7000033, 7000034, 7000035, 7000030, 7000020, 7000066, 7000096, 7000043,
                7000056, 7000053, 7000042, 7000057, 7000058, 7000073, 7000097, 7000100, 7000101, 7000098, 7000099,
            },
            new int[] { // duan-xuan
                10000001, 10000002, 10000003, 10000004, 10000005, 10000006, 10000008, 10000007, 10000009, 10000010, 10000011, 10000012,
                10000013, 10000014, 10000015, 10000016, 10000017, 10000018, 10000019, 10000021, 10000022, 10000032, 10000023, 10000097,
                10000026, 10000024, 10000036, 10000027, 10000031, 10000028, 10000029, 10000030, 10000020, 10000034, 10000033, 10000090,
                10000044, 10000025, 10000035, 10000037, 10000038, 10000050, 10000039, 10000040, 10000042, 10000043, 10000092, 10000091,
                10000045, 10000046, 10000048, 10000047, 10000041, 10000068, 10000051, 10000052, 10000094, 10000093, 10000095, 10000096,
            },
            new int[] { // elixirist
                2000003, 2000002, 2000001, 2000006, 2000005, 2000004, 2000009, 2000007, 2000008, 2000011, 2000010, 2000012,
                2000013, 2000014, 2000015,
            },
            new int[] { // fuluist
                3000001, 3000002, 3000003, 3000005, 3000006, 3000004, 3000009, 3000007, 3000008, 3000010, 3000011, 3000012,
                3000014, 3000013, 3000015,
            },
            new int[] { // musician
                5000001, 5000002, 5000003, 5000006, 5000005, 5000004, 5000007, 5000008, 5000009, 5000010, 5000011, 5000012,
                5000015, 5000013, 5000014,
            },
            new int[] { // painter
                6000001, 6000002, 6000003, 6000004, 6000005, 6000006, 6000007, 6000008, 6000009, 6000010, 6000011, 6000014,
                6000012, 6000013, 6000015,
            },
            new int[] { // formation-master
                8000001, 8000002, 8000003, 8000004, 8000005, 8000006, 8000007, 8000008, 8000009, 8000011, 8000010, 8000016,
                8000013, 8000012, 8000014,
            },
            new int[] { // plant-master
                9000001, 9000002, 9000003, 9000008, 9000006, 9000009, 9000004, 9000007, 9000005, 9000010, 9000012, 9000013,
                9000014, 9000015, 9000011,
            },
            new int[] { // fortune-teller
                11000001, 11000022, 11000003, 11000009, 11000023, 11000007, 11000005, 11000024, 11000011, 11000013, 11000014, 11000025,
                11000018, 11000021, 11000019,
            },
        };

        public static int[] Ids(int group)
        {
            return group > 0 && group < Groups.Length ? Groups[group] : null;
        }

        public static int CountKey(int id)
        {
            switch (id)
            {
                case 11000004: return 11000003;
                case 11000008: return 11000007;
                case 11000012: return 11000011;
                case 11000026: return 11000025;
                case 11000020: return 11000019;
                default: return id;
            }
        }

        public static string TargetKey(string name)
        {
            if (name == null) return "";
            string key = name.Replace("·", "•");
            switch (key)
            {
                case "万法归剑": return "万法归灵剑";
                case "崩拳•绛龙": return "崩拳•降龙";
                case "金灵•巨鼎": return "金灵•巨鼎落";
                case "天谕•攻": return "天谕•守";
                case "天运•趋吉": return "天运•避凶";
                case "天命•重现": return "天命•飞逝";
                case "天星•御心": return "天星•牵引";
                case "天机•逆施": return "天机•顺应";
                case "凶相": return "凶象";
                case "纸落云烟": return "落纸云烟";
                default: return key;
            }
        }

        // The three exchange vouchers encode their printed phase in the rarity digits.
        public static int VoucherPhase(int id)
        {
            int kind = id % 10000;
            if (id < 99000001 || id > 99050003 || kind < 1 || kind > 3) return 0;
            return id / 10000 % 100 + 1;
        }

        public static bool IsGrowthBaseId(int baseId)
        {
            return (baseId >= 9000001 && baseId <= 9000013)
                || (baseId >= 9000016 && baseId <= 9000027);
        }

        public static int CopiesForCard(int rarity, bool isAutoGrowth)
        {
            if (isAutoGrowth) return 1;
            if (rarity == 1) return 2;
            if (rarity >= 2) return 4;
            return 1;
        }

        public static bool IsBetterHaloCandidate(int rarity, int copies, int bestRarity, int bestCopies)
        {
            return rarity < bestRarity || (rarity == bestRarity && copies < bestCopies);
        }

        // The counter can be sparse. A reported zero is authoritative, just like
        // a positive count. Return the initial mass for cumulative deck selection.
        public static int Complete(IntIntMap counts, CardMetaMap meta, int group, int phase)
        {
            int[] ids = Ids(group);
            if (ids == null) return 0;
            int total = 0;
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                CardInfo card = meta.GetOrNull(id);
                if (card == null || card.Phase > phase) continue;
                int copies = id == 2000012 || id == 2000014 || id == 2000015
                    ? 3 : (card.Phase == 5 ? 6 : 8);
                total += copies;
                if (!counts.Contains(id)) counts.Set(id, copies);
            }
            return total;
        }
    }
}
