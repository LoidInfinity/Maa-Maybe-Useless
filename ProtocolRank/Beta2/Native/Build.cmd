@echo off
setlocal
if "%~3"=="" exit /b 2
call "%~1" >nul
if errorlevel 1 exit /b 1
if not exist "%~3" mkdir "%~3"
cl.exe /nologo /utf-8 /std:c++20 /EHsc /MD /O2 /LD /DNOMINMAX /I"%~2\include" /I"%~2\include\opencv4" "%~dp0Read.cpp" /Fo"%~3\Read.obj" /link /implib:"%~3\RankReader.lib" /out:"%~3\RankReader.dll" /libpath:"%~2\lib" fastdeploy_ppocr.lib opencv_world4.lib
exit /b %errorlevel%
