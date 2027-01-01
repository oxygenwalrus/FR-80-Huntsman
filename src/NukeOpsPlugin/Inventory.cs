using System;

namespace NukeOps.NX
{
    internal sealed class Inventory
    {
        int air, stratos, sea, jester, helios;
        readonly bool custom, aryx, wings, nuclear;
        internal Inventory(int a, int s, int w, int j, int h, bool custom=true, bool aryx=true, bool wings=true, bool nuclear=true)
        {
            air=a; stratos=s; sea=w; jester=j; helios=h;
            this.custom=custom; this.aryx=aryx; this.wings=wings; this.nuclear=nuclear;
        }

        internal bool Take(int station, string key, int rounds, bool atomic)
        {
            bool Has(string token) => key.IndexOf(token, StringComparison.OrdinalIgnoreCase)>=0;
            if ((!wings && (station==5 || station==6)) || (!nuclear && atomic) ||
                (!custom && (Has("HW_") || Has("NX_M62_Kestrel") || Has("Solstice"))) ||
                (!aryx && (Has("Aryx_") || Has("NXA_")))) return false;
            bool st=Has("HW_stratos"), sw=Has("HW_ashm"), je=Has("HeavyRocket1"), he=Has("HW_hypersonic");
            bool aa=st || Has("HW_archangel") || Has("AAM") || Has("SRIRM1") || Has("LRIRM1");
            bool Over(int left) => left>=0 && rounds>left;
            if ((aa && Over(air)) || (st && Over(stratos)) || (sw && Over(sea)) ||
                (je && Over(jester)) || (he && Over(helios))) return false;
            if (aa && air>=0) air-=rounds;
            if (st && stratos>=0) stratos-=rounds;
            if (sw && sea>=0) sea-=rounds;
            if (je && jester>=0) jester-=rounds;
            if (he && helios>=0) helios-=rounds;
            return true;
        }
    }
}
