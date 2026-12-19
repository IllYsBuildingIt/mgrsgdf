package com.mgrsgdf.app;

interface IShellUserService {
    String[] runCommand(String command);
    void destroy();
}
