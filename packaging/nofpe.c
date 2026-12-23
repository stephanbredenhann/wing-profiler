/* Debian builds xfoil with floating-point traps on, so a harmless overflow inside its solver kills it.
   Preloading this empty replacement for the runtime call that sets the traps lets it carry on. */
void _gfortran_set_fpe(int x) { (void)x; }
